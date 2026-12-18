import React, { useEffect, useRef, useState } from 'react';
import {
  BackHandler,
  DeviceEventEmitter,
  NativeModules,
  Keyboard,
  Pressable,
  RefreshControl,
  ScrollView,
  StyleSheet,
  Text,
  TextInput,
  View,
} from 'react-native';
import { Disconnect, Preference, Review } from './Actions';
import type { Session } from './client';
import { MoreGroup } from './MoreGroup';
import { Privacy } from './Privacy';
import { AgentAvatar, Avatar, ChatRow } from './ChatRow';
import { Conversation } from './Conversation';
import { Brand, Button, Icon, Row, useDesign, themed } from './design';
import type { Operations } from './Pairing';

const tabs = ['Home', 'Chats', 'Inbox', 'More'] as const;
type Tab = (typeof tabs)[number];

export function Workspace(operations: Operations) {
  const { c, s } = useDesign();
  const ui = useStyles();
  const { client, snapshot, busy, run } = operations;
  const { agents, sessions, decisions, settings, user, installation, activeSessionId, status } = snapshot;
  const online = status === 'online';
  const [tab, setTab] = useState<Tab>('Home');
  const scroll = useRef<React.ComponentRef<typeof ScrollView>>(null);
  const positions = useRef<Record<string, number>>({});
  const [keyboard, setKeyboard] = useState(false);
  useEffect(() => {
    const show = Keyboard.addListener('keyboardDidShow', () => setKeyboard(true));
    const hide = Keyboard.addListener('keyboardDidHide', () => setKeyboard(false));
    return () => {
      show.remove();
      hide.remove();
    };
  }, []);
  const [drafts, setDrafts] = useState<Record<string, string>>({});
  const [reading, setReading] = useState(false);
  const [creating, setCreating] = useState(false);
  const [ask, setAsk] = useState<string>();
  const [focusChat, setFocusChat] = useState('');
  useEffect(() => {
    if (!online || !NativeModules.Kautuka?.takeAsk) return;
    let alive = true;
    const consume = async () => {
      const text = await NativeModules.Kautuka.takeAsk().catch(() => null);
      if (!alive || typeof text !== 'string') return;
      Keyboard.dismiss();
      setEditing('');
      setGroup('');
      setReading(false);
      setTab('Chats');
      setAsk(text);
      setCreating(true);
    };
    const subscription = DeviceEventEmitter.addListener('KautukaAsk', consume);
    void consume();
    return () => {
      alive = false;
      subscription.remove();
    };
  }, [online]);
  useEffect(() => {
    if (!creating) setAsk(undefined);
  }, [creating]);
  const [search, setSearch] = useState('');
  const [editing, setEditing] = useState('');
  const [folded, setFolded] = useState<Record<string, boolean>>({});
  const [searchFolded, setSearchFolded] = useState<Record<string, boolean>>({});
  const [group, setGroup] = useState('');
  const [refresh, renew] = useState(0);
  const extras = client.openGroup
    ? ['Memory', 'Workflows', 'Skills', 'Channels', ...(snapshot.admin ? ['Members'] : [])]
    : [];
  const groups = [
    ...new Set(settings.map((entry) => entry.group).filter((value): value is string => !!value)),
    ...extras,
  ];
  const active = sessions.find((session) => session.id === activeSessionId);
  const query = search.trim().toLowerCase();
  const visible =
    tab === 'Home'
      ? sessions.slice(0, 6)
      : sessions.filter((item) => (item.title + ' ' + item.agentName).toLowerCase().includes(query));

  const buckets = new Map<string, { name: string; chats: Session[] }>();
  if (tab === 'Chats') {
    for (const agent of agents) buckets.set(agent.id, { name: agent.name, chats: [] });
    for (const chat of visible) {
      if (!buckets.has(chat.agentId)) buckets.set(chat.agentId, { name: chat.agentName, chats: [] });
      buckets.get(chat.agentId)!.chats.push(chat);
    }
  }
  const editor = settings.find((item) => item.agent?.id === editing && !!editing);
  const screen = editing || (creating ? 'create' : tab === 'More' && group ? group : tab);
  const restore = useRef('');
  function editAgent(id: string) {
    Keyboard.dismiss();
    restore.current = screen;
    setEditing(id);
    if (tab === 'More') setGroup('Agents');
  }
  function go(next: Tab) {
    Keyboard.dismiss();
    if (next === tab && !reading && !editing && !creating) {
      scroll.current?.scrollTo({ y: 0, animated: true });
      positions.current[next] = 0;
    }
    if (reading && next === 'Chats') restore.current = 'Chats';
    setEditing('');
    setGroup('');
    setTab(next);
    setCreating(false);
    setReading(false);
    if (next !== 'Chats') {
      setSearch('');
      positions.current.Chats = 0;
    }
  }

  useEffect(() => {
    const listener = BackHandler.addEventListener('hardwareBackPress', () => {
      if (editing) {
        setEditing('');
        return true;
      }
      if (reading || creating) {
        setReading(false);
        setCreating(false);
        return true;
      }
      if (group) {
        restore.current = 'More';
        setGroup('');
        return true;
      }
      if (search) {
        setSearch('');
        return true;
      }
      if (tab !== 'Home') {
        setTab('Home');
        return true;
      }
      return false;
    });
    return () => listener.remove();
  }, [reading, creating, tab, editing, group, search]);

  function open(item: Session) {
    run(async () => {
      await client.open(item);
      setFolded((old) => ({ ...old, [item.agentId]: false }));
      Keyboard.dismiss();
      restore.current = screen;
      setReading(true);
    });
  }

  function create(agentId: string) {
    run(async () => {
      await client.create(agentId);
      const sessionId = client.getSnapshot().activeSessionId;
      if (sessionId && ask !== undefined) {
        setFocusChat(sessionId);
        if (ask) setDrafts((old) => ({ ...old, [sessionId]: ask }));
      }
      setFolded((old) => ({ ...old, [agentId]: false }));
      restore.current = tab;
      setCreating(false);
      setReading(true);
    });
  }

  const newChat = (
    <Button
      label="New chat"
      icon="compose"
      disabled={!online || busy || !agents.length}
      onPress={() => (agents.length === 1 ? create(agents[0]!.id) : setCreating(true))}
    />
  );

  return (
    <>
      {!online && (
        <View style={[s.row, ui.banner]}>
          <Text style={[s.small, s.fill]} accessibilityLiveRegion="polite">
            {status === 'connecting' ? 'Reconnecting…' : 'Offline. Messages and requests may be out of date.'}
          </Text>
          <Button
            tone="secondary"
            disabled={busy}
            label="Retry"
            onPress={() =>
              run(async () => {
                await client.refresh();
                renew((n) => n + 1);
              })
            }
          />
        </View>
      )}
      {reading && active ? (
        <Conversation
          key={active.id}
          {...operations}
          session={active}
          focusPrompt={focusChat === active.id}
          draft={drafts[active.id] ?? ''}
          setDraft={(text) => setDrafts((old) => ({ ...old, [active.id]: text }))}
          back={() => {
            Keyboard.dismiss();
            setReading(false);
          }}
        />
      ) : (
        <View style={s.fill}>
          <View style={[s.row, ui.toolbar]}>
            {editor || creating || group ? (
              <>
                <Button
                  compact
                  label={
                    creating
                      ? 'Cancel'
                      : !editor
                      ? 'Back to More'
                      : tab === 'Chats'
                      ? 'Back to chats'
                      : 'Back to agents'
                  }
                  icon="back"
                  tone="secondary"
                  onPress={() => {
                    if (!editor && !creating) {
                      restore.current = 'More';
                      setGroup('');
                    }
                    setCreating(false);
                    setEditing('');
                  }}
                />
                {editor?.agent && <AgentAvatar agent={editor.agent} size={32} />}
                <Text style={[s.heading, s.fill]} numberOfLines={1} accessibilityRole="header">
                  {editor?.title ?? (group || (ask !== undefined ? 'Ask Kautuka' : 'New chat'))}
                </Text>
              </>
            ) : (
              <>
                <View style={s.fill}>
                  {tab === 'Home' ? (
                    <Brand />
                  ) : (
                    <Text style={s.heading} accessibilityRole="header">
                      {tab}
                    </Text>
                  )}
                </View>
                {tab === 'Home' && (
                  <View style={[s.row, ui.connection]}>
                    <View style={[ui.online, !online && ui.offline]} />
                    <Text style={ui.hint}>{online ? 'Connected' : 'Offline'}</Text>
                  </View>
                )}
                <Button
                  label="Refresh"
                  compact
                  tone="secondary"
                  icon="refresh"
                  disabled={busy}
                  onPress={() =>
                    run(async () => {
                      await client.refresh();
                      renew((n) => n + 1);
                    })
                  }
                />
              </>
            )}
          </View>
          <ScrollView
            ref={scroll}
            onScroll={(event) => {
              if (restore.current !== screen) positions.current[screen] = event.nativeEvent.contentOffset.y;
            }}
            scrollEventThrottle={100}
            onContentSizeChange={() => {
              if (restore.current !== screen) return;
              restore.current = '';
              const y = positions.current[screen] ?? 0;
              requestAnimationFrame(() => scroll.current?.scrollTo({ y, animated: false }));
            }}
            style={s.fill}
            keyboardDismissMode="on-drag"
            keyboardShouldPersistTaps="handled"
            key={screen}
            contentContainerStyle={[
              s.section,
              ui.content,
              (tab === 'Home' || tab === 'Chats') && !editor && !creating && ui.withFab,
            ]}
            refreshControl={
              <RefreshControl
                colors={[c.blue]}
                progressBackgroundColor={c.surface}
                refreshing={false}
                onRefresh={() =>
                  run(async () => {
                    await client.refresh();
                    renew((n) => n + 1);
                  })
                }
              />
            }
          >
            {editor ? (
              <>
                <Preference key={editor.id + '-' + editor.agent!.revision} item={editor} {...operations} />
              </>
            ) : extras.includes(group) ? (
              <MoreGroup key={group} name={group} refresh={refresh} {...operations} />
            ) : group ? (
              <View style={s.gap}>
                {settings
                  .filter((item) => item.group === group)
                  .map((item) =>
                    item.agent ? (
                      <Pressable
                        key={item.id}
                        android_ripple={{ color: '#8295B228' }}
                        style={[s.row, s.item]}
                        accessibilityRole="button"
                        accessibilityLabel={'Settings for ' + item.title}
                        onPress={() => editAgent(item.agent!.id)}
                      >
                        <AgentAvatar agent={item.agent} />
                        <View style={s.fill}>
                          <Text style={s.strong}>{item.title}</Text>
                          <Text numberOfLines={1} style={s.small}>
                            {item.detail}
                          </Text>
                        </View>
                        <Icon name="next" size={18} color={c.muted} />
                      </Pressable>
                    ) : (
                      <Preference key={item.id} item={item} {...operations} />
                    ),
                  )}
              </View>
            ) : creating ? (
              <>
                <Text accessibilityRole="header" style={s.hero}>
                  Choose an agent
                </Text>
                {ask !== undefined && (
                  <View style={s.card}>
                    {!!ask && (
                      <Text style={s.body} numberOfLines={4}>
                        {ask}
                      </Text>
                    )}
                    <Text style={s.small}>
                      {ask ? 'Review the draft before sending.' : 'Start a new chat.'} Check where replies go
                      before sending.
                    </Text>
                  </View>
                )}
                <View>
                  {agents.map((agent) => (
                    <Row
                      key={agent.id}
                      leading={<AgentAvatar agent={agent} />}
                      title={agent.name}
                      disabled={!online || busy}
                      onPress={() => create(agent.id)}
                    />
                  ))}
                </View>
              </>
            ) : (
              <>
                {tab === 'Home' && (!!decisions.length || snapshot.inboxAvailable === false) && (
                  <Pressable
                    style={[s.row, ui.attention]}
                    android_ripple={{ color: '#8295B238' }}
                    accessibilityRole="button"
                    accessibilityLabel="Review requests"
                    onPress={() => go('Inbox')}
                  >
                    <Icon name="Inbox" />
                    <View style={s.fill}>
                      <Text style={s.strong}>
                        {snapshot.inboxAvailable === false
                          ? 'Inbox unavailable'
                          : decisions.length === 1
                          ? '1 request needs you'
                          : decisions.length + ' requests need you'}
                      </Text>
                      {!!decisions[0] && (
                        <Text numberOfLines={1} style={s.small}>
                          {decisions[0].title}
                        </Text>
                      )}
                    </View>
                    <Icon name="next" size={18} />
                  </Pressable>
                )}
                {tab === 'Chats' && sessions.length > 0 && (
                  <View style={[s.row, ui.search]}>
                    <Icon name="search" color={c.muted} />
                    <TextInput
                      value={search}
                      onChangeText={(value) => {
                        setSearch(value);
                        setSearchFolded({});
                        positions.current.Chats = 0;
                      }}
                      placeholder="Search chats or agents"
                      accessibilityLabel="Search chats or helpers"
                      placeholderTextColor={c.muted}
                      style={[s.fill, s.body, ui.searchBox]}
                    />
                    {!!search && (
                      <Button
                        compact
                        icon="close"
                        tone="secondary"
                        label="Clear search"
                        onPress={() => setSearch('')}
                      />
                    )}
                  </View>
                )}
                {(tab === 'Home' || tab === 'Chats') && (
                  <View>
                    {tab === 'Home' && (
                      <View style={[s.row, ui.recent]}>
                        <Text style={[s.heading, s.fill]}>Recent chats</Text>
                        {sessions.length > visible.length && (
                          <Pressable
                            accessibilityRole="button"
                            accessibilityLabel="All chats"
                            hitSlop={10}
                            onPress={() => go('Chats')}
                          >
                            <Text style={ui.link}>View all</Text>
                          </Pressable>
                        )}
                      </View>
                    )}
                    {visible.length === 0 && (tab === 'Home' || !!query || !agents.length) && (
                      <Text style={[s.small, ui.empty]}>
                        {query
                          ? 'No matching chats.'
                          : !online
                          ? 'Reconnect to load your chats.'
                          : !agents.length
                          ? 'Set up a helper in Kautuka on your computer to start chatting.'
                          : 'Your conversations will appear here.'}
                      </Text>
                    )}
                    {tab === 'Chats' &&
                      Array.from(buckets, ([id, { name, chats }]) => {
                        if (query && !chats.length) return null;
                        const expanded = !(query ? searchFolded : folded)[id];
                        const toggle = query ? setSearchFolded : setFolded;
                        return (
                          <View key={id} style={ui.agent}>
                            <View style={s.row}>
                              <Pressable
                                accessibilityRole="button"
                                accessibilityLabel={name + ' chats'}
                                accessibilityState={{ expanded }}
                                onPress={() => toggle((old) => ({ ...old, [id]: expanded }))}
                                style={[s.row, s.fill, ui.agentHeader]}
                              >
                                <AgentAvatar agent={agents.find((a) => a.id === id)} size={32} />
                                <Text style={[s.strong, s.fill]}>{name}</Text>
                                <Text style={ui.hint}>{chats.length}</Text>
                                <Icon name={expanded ? 'down' : 'next'} color={c.muted} size={16} />
                              </Pressable>
                              {settings.some((item) => item.agent?.id === id) && (
                                <Button
                                  compact
                                  icon="settings"
                                  tone="secondary"
                                  label={'Settings for ' + name}
                                  onPress={() => editAgent(id)}
                                />
                              )}
                              {agents.some((agent) => agent.id === id) && (
                                <Button
                                  compact
                                  icon="add"
                                  tone="secondary"
                                  label={'New chat with ' + name}
                                  disabled={busy || !online}
                                  onPress={() => create(id)}
                                />
                              )}
                            </View>
                            {expanded && (
                              <View style={ui.children}>
                                {!chats.length && <Text style={s.small}>No chats yet</Text>}
                                {chats.map((item) => (
                                  <ChatRow
                                    grouped
                                    key={item.id}
                                    session={item}
                                    draft={drafts[item.id]}
                                    disabled={busy || !online}
                                    onPress={() => open(item)}
                                  />
                                ))}
                              </View>
                            )}
                          </View>
                        );
                      })}
                    {tab === 'Home' &&
                      visible.map((item) => (
                        <ChatRow
                          key={item.id}
                          agent={agents.find((a) => a.id === item.agentId)}
                          session={item}
                          draft={drafts[item.id]}
                          disabled={busy || !online}
                          onPress={() => open(item)}
                        />
                      ))}
                  </View>
                )}
                {tab === 'Inbox' && (
                  <>
                    {decisions.length === 0 && (
                      <View style={ui.caughtUp}>
                        <View style={ui.emptyIcon}>
                          <Icon name="Inbox" size={32} />
                        </View>
                        <Text style={s.heading}>
                          {snapshot.inboxAvailable === false || !online
                            ? 'Inbox unavailable'
                            : 'All caught up'}
                        </Text>
                        <Text style={s.small}>
                          {snapshot.inboxAvailable === false
                            ? 'Refresh to check requests.'
                            : online
                            ? 'No requests waiting for your review.'
                            : 'Reconnect to check pending requests.'}
                        </Text>
                      </View>
                    )}
                    {decisions.map((item) => (
                      <Review key={item.kind + ':' + item.id} item={item} {...operations} />
                    ))}
                  </>
                )}
                {tab === 'More' && (
                  <>
                    <View style={[s.row, ui.account]}>
                      <Avatar name={user || 'K'} />
                      <View style={s.fill}>
                        <Text style={s.heading}>{user || 'My account'}</Text>
                        {!!installation && <Text style={s.body}>{installation}</Text>}
                        <Text style={s.small}>{online ? 'Connected account' : 'Offline'}</Text>
                      </View>
                    </View>
                    <Privacy />
                    {settings.length > 0 && <Text style={s.heading}>Settings</Text>}
                    {!!groups.length && (
                      <View style={ui.settingsList}>
                        {groups.map((name) => (
                          <Pressable
                            key={name}
                            accessibilityRole="button"
                            accessibilityLabel={name}
                            android_ripple={{ color: '#8295B229' }}
                            style={[s.row, ui.category]}
                            onPress={() => setGroup(name)}
                          >
                            <Icon
                              name={
                                name === 'Agents'
                                  ? 'agents'
                                  : name === 'Devices'
                                  ? 'device'
                                  : name === 'Connectors'
                                  ? 'plug'
                                  : name === 'Models'
                                  ? 'models'
                                  : name === 'Workflows'
                                  ? 'share'
                                  : name === 'Channels'
                                  ? 'Chats'
                                  : name === 'Memory'
                                  ? 'memory'
                                  : name === 'Skills'
                                  ? 'skill'
                                  : name === 'Members'
                                  ? 'agents'
                                  : 'cloud'
                              }
                              size={22}
                            />
                            <Text style={[s.body, s.fill]}>{name}</Text>
                            <Icon name="next" size={18} color={c.muted} />
                          </Pressable>
                        ))}
                      </View>
                    )}
                    {settings
                      .filter((item) => !item.group)
                      .map((item) => (
                        <Preference key={item.id} item={item} {...operations} />
                      ))}
                    <Disconnect {...operations} />
                  </>
                )}
              </>
            )}
          </ScrollView>
          {!editor && !creating && !keyboard && (tab === 'Chats' || tab === 'Home') && (
            <View style={ui.fab}>{newChat}</View>
          )}
        </View>
      )}
      {!(reading && keyboard) && (
        <View style={ui.nav} accessibilityRole="tablist">
          {tabs.map((name) => {
            const selected = name === (reading ? 'Chats' : tab);
            const color = selected ? c.blue : c.muted;
            return (
              <Pressable
                android_ripple={{ color: '#8295B22B', borderless: false }}
                accessibilityRole="tab"
                accessibilityState={{ selected }}
                accessibilityLabel={name}
                onPress={() => go(name)}
                key={name}
                style={({ pressed }) => [ui.tab, pressed && s.pressed]}
              >
                <View style={[ui.pill, selected && ui.highlight]}>
                  <Icon name={name} color={color} />
                  {name === 'Inbox' && decisions.length > 0 && <View style={ui.badge} />}
                </View>
                <Text style={[ui.label, { color }]}>{name}</Text>
              </Pressable>
            );
          })}
        </View>
      )}
    </>
  );
}

const useStyles = themed((c) =>
  StyleSheet.create({
    settingsList: { backgroundColor: c.surface, borderRadius: 16, overflow: 'hidden' },
    category: { minHeight: 50, paddingHorizontal: 15, gap: 13 },
    caughtUp: { paddingVertical: 80, alignItems: 'center', gap: 8 },
    emptyIcon: { padding: 18, borderRadius: 36, backgroundColor: c.pale, marginBottom: 8 },
    fab: {
      position: 'absolute',
      right: 18,
      bottom: 18,
      borderRadius: 28,
      elevation: 4,
      backgroundColor: c.surface,
    },
    withFab: { paddingBottom: 104 },
    content: { paddingTop: 6, gap: 12 },
    search: { paddingLeft: 16, paddingRight: 6, backgroundColor: c.wash, borderRadius: 28 },
    searchBox: { minHeight: 48 },
    connection: { gap: 6 },
    offline: { backgroundColor: c.red },
    hint: { color: c.muted, fontSize: 13 },
    recent: { paddingBottom: 8, paddingTop: 6 },
    link: { color: c.blue, fontWeight: '500', fontSize: 13 },
    account: { gap: 14, paddingVertical: 6 },
    agent: {
      paddingVertical: 4,
      borderBottomWidth: StyleSheet.hairlineWidth,
      borderColor: c.border,
    },
    agentHeader: { minHeight: 48 },
    children: {
      marginLeft: 17,
      paddingLeft: 24,
      borderLeftWidth: 1,
      borderColor: c.border,
      paddingVertical: 4,
    },
    toolbar: { paddingLeft: 18, paddingRight: 8, minHeight: 56 },
    online: { width: 8, height: 8, borderRadius: 4, backgroundColor: c.green },
    banner: {
      paddingHorizontal: 16,
      paddingVertical: 8,
      backgroundColor: c.notice,
    },
    attention: { backgroundColor: c.pale, padding: 16, borderRadius: 18, overflow: 'hidden' },
    empty: { paddingVertical: 12 },
    nav: {
      flexDirection: 'row',
      backgroundColor: c.surface,
      borderTopColor: c.border,
      borderTopWidth: StyleSheet.hairlineWidth,
      paddingVertical: 8,
    },
    tab: { flex: 1, alignItems: 'center', gap: 2, minHeight: 48 },
    pill: { paddingVertical: 4, paddingHorizontal: 15, borderRadius: 20 },
    highlight: { backgroundColor: c.pale },
    label: { fontSize: 12, fontWeight: '500' },
    badge: {
      backgroundColor: '#E34234',
      width: 8,
      height: 8,
      borderRadius: 4,
      position: 'absolute',
      top: 0,
      right: 12,
    },
  }),
);
