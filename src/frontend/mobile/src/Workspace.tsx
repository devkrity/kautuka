import React, { useEffect, useState } from 'react';
import {
  BackHandler,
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
import { Privacy } from './Privacy';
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
  const [search, setSearch] = useState('');
  const [editing, setEditing] = useState('');
  const [folded, setFolded] = useState<Record<string, boolean>>({});
  const [searchFolded, setSearchFolded] = useState<Record<string, boolean>>({});
  const [group, setGroup] = useState('');
  const groups = [
    ...new Set(settings.map((entry) => entry.group).filter((value): value is string => !!value)),
  ];
  const active = sessions.find((session) => session.id === activeSessionId);
  const query = search.trim().toLowerCase();
  const visible =
    tab === 'Home'
      ? sessions.slice(0, 4)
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
  function editAgent(id: string) {
    setEditing(id);
    setGroup('Agents');
  }
  function go(next: Tab) {
    setEditing('');
    setGroup('');
    setTab(next);
    setCreating(false);
    setReading(false);
    setSearch('');
  }

  useEffect(() => {
    const listener = BackHandler.addEventListener('hardwareBackPress', () => {
      if (editing) {
        setEditing('');
        return true;
      }
      if (reading || creating) {
        go('Chats');
        return true;
      }
      if (tab !== 'Home') {
        go('Home');
        return true;
      }
      return false;
    });
    return () => listener.remove();
  }, [reading, creating, tab, editing]);

  function open(item: Session) {
    run(async () => {
      await client.open(item);
      setFolded((old) => ({ ...old, [item.agentId]: false }));
      go('Chats');
      setReading(true);
    });
  }

  function create(agentId: string) {
    run(async () => {
      await client.create(agentId);
      setFolded((old) => ({ ...old, [agentId]: false }));
      go('Chats');
      setReading(true);
    });
  }

  const newChat = (
    <Button
      label="New chat"
      icon="add"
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
            onPress={() => run(() => client.refresh())}
          />
        </View>
      )}
      {reading && active ? (
        <Conversation
          key={active.id}
          {...operations}
          session={active}
          draft={drafts[active.id] ?? ''}
          setDraft={(text) => setDrafts((old) => ({ ...old, [active.id]: text }))}
          back={() => go('Chats')}
        />
      ) : (
        <>
          <View style={[s.row, ui.toolbar]}>
            <View style={s.fill}>
              <Brand />
            </View>
            {online && <View style={ui.online} />}
            <Text style={s.small}>{online ? 'Connected' : 'Offline'}</Text>
            <Button
              label="Refresh"
              tone="secondary"
              compact
              icon="refresh"
              disabled={busy}
              onPress={() => run(() => client.refresh())}
            />
          </View>
          <ScrollView
            style={s.fill}
            keyboardShouldPersistTaps="handled"
            key={editing || (creating ? 'create' : tab)}
            contentContainerStyle={s.section}
            refreshControl={
              <RefreshControl refreshing={false} onRefresh={() => run(() => client.refresh())} />
            }
          >
            {editor ? (
              <>
                <View style={s.row}>
                  <Button
                    compact
                    label={tab === 'Chats' ? 'Back to chats' : 'Back to agents'}
                    icon="back"
                    tone="secondary"
                    onPress={() => setEditing('')}
                  />
                  <Text style={[s.heading, s.fill]} accessibilityRole="header">
                    {editor.title}
                  </Text>
                </View>
                <Preference key={editor.id + '-' + editor.agent!.revision} item={editor} {...operations} />
              </>
            ) : creating ? (
              <>
                <Text accessibilityRole="header" style={s.hero}>
                  Choose a helper
                </Text>
                <View>
                  {agents.map((agent) => (
                    <Row
                      key={agent.id}
                      title={agent.name}
                      disabled={!online || busy}
                      onPress={() => create(agent.id)}
                    />
                  ))}
                </View>
                <Button label="Cancel" tone="secondary" onPress={() => setCreating(false)} />
              </>
            ) : (
              <>
                <Text accessibilityRole="header" style={s.hero}>
                  {tab === 'Home' ? (user ? 'Hello, ' + user : 'Home') : tab}
                </Text>
                {tab === 'Home' && (
                  <>
                    <View style={[s.card, ui.attention]}>
                      <View style={s.row}>
                        <Icon name="Inbox" color={c.white} />
                        <Text style={[s.strong, ui.bright, s.fill]}>
                          {!online
                            ? 'Last known activity'
                            : snapshot.inboxAvailable === false
                            ? 'Inbox unavailable'
                            : decisions.length === 0
                            ? 'Nothing waiting for review'
                            : decisions.length === 1
                            ? '1 request needs you'
                            : decisions.length + ' requests need you'}
                        </Text>
                      </View>
                      {decisions.length > 0 ? (
                        <>
                          <Text style={[s.body, ui.bright]}>{decisions[0]!.title}</Text>
                          <Button tone="secondary" label="Review requests" onPress={() => go('Inbox')} />
                        </>
                      ) : (
                        <Text style={[s.body, ui.bright]}>
                          When a helper needs your permission, you’ll see it here.
                        </Text>
                      )}
                    </View>
                    {newChat}
                  </>
                )}
                {tab === 'Chats' && (
                  <>
                    {newChat}
                    {sessions.length > 0 && (
                      <TextInput
                        value={search}
                        onChangeText={(value) => {
                          setSearch(value);
                          setSearchFolded({});
                        }}
                        placeholder="Search chats or helpers"
                        accessibilityLabel="Search chats or helpers"
                        placeholderTextColor={c.muted}
                        style={s.input}
                      />
                    )}
                  </>
                )}
                {(tab === 'Home' || tab === 'Chats') && (
                  <View>
                    {tab === 'Home' && <Text style={s.heading}>Recent chats</Text>}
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
                                <Icon name={expanded ? 'down' : 'next'} size={18} />
                                <Text style={[s.strong, s.fill]}>{name}</Text>
                                <Text style={s.small}>{chats.length}</Text>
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
                                  <Row
                                    key={item.id}
                                    title={item.title || 'Untitled chat'}
                                    detail={item.status}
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
                        <Row
                          key={item.id}
                          title={item.title || 'Untitled chat'}
                          detail={[item.agentName, item.status].filter(Boolean).join(' · ')}
                          disabled={busy || !online}
                          onPress={() => open(item)}
                        />
                      ))}
                    {tab === 'Home' && sessions.length > visible.length && (
                      <Button tone="secondary" label="All chats" onPress={() => go('Chats')} />
                    )}
                  </View>
                )}
                {tab === 'Inbox' && (
                  <>
                    {decisions.length === 0 && (
                      <Text style={s.body}>
                        {snapshot.inboxAvailable === false
                          ? 'Refresh to check requests.'
                          : online
                          ? 'You’re up to date. No pending requests.'
                          : 'Reconnect to check pending requests.'}
                      </Text>
                    )}
                    {decisions.map((item) => (
                      <Review key={item.kind + ':' + item.id} item={item} {...operations} />
                    ))}
                  </>
                )}
                {tab === 'More' && (
                  <>
                    <View style={s.card}>
                      <Text style={s.small}>Connected account</Text>
                      <Text style={s.heading}>{user || 'My account'}</Text>
                      {!!installation && <Text style={s.body}>{installation}</Text>}
                    </View>
                    <Privacy />
                    {settings.length > 0 && <Text style={s.heading}>Settings</Text>}
                    {groups.map((name) => (
                      <View key={name} style={s.gap}>
                        <Row
                          title={name}
                          detail={group === name ? 'Hide' : undefined}
                          onPress={() => setGroup(group === name ? '' : name)}
                        />
                        {group === name &&
                          settings
                            .filter((item) => item.group === name)
                            .map((item) =>
                              item.agent ? (
                                <Row
                                  key={item.id}
                                  title={item.title}
                                  detail={item.detail}
                                  onPress={() => editAgent(item.agent!.id)}
                                />
                              ) : (
                                <Preference key={item.id} item={item} {...operations} />
                              ),
                            )}
                      </View>
                    ))}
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
        </>
      )}
      {!(reading && keyboard) && (
        <View style={ui.nav} accessibilityRole="tablist">
          {tabs.map((name) => {
            const selected = name === tab;
            const color = selected ? c.blue : c.muted;
            return (
              <Pressable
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
    agent: {
      paddingVertical: 8,
      borderBottomWidth: StyleSheet.hairlineWidth,
      borderColor: c.border,
    },
    agentHeader: { minHeight: 48 },
    children: {
      marginLeft: 9,
      paddingLeft: 16,
      borderLeftWidth: 2,
      borderColor: c.border,
      paddingVertical: 4,
    },
    toolbar: { paddingHorizontal: 18, paddingTop: 12 },
    online: { width: 8, height: 8, borderRadius: 4, backgroundColor: c.green },
    banner: {
      paddingHorizontal: 16,
      paddingVertical: 8,
      backgroundColor: c.notice,
    },
    attention: {
      backgroundColor: c.ink,
      borderColor: c.ink,
      gap: 16,
      padding: 20,
    },
    bright: { color: c.white },
    empty: { paddingVertical: 12 },
    nav: {
      flexDirection: 'row',
      borderTopColor: c.border,
      borderTopWidth: StyleSheet.hairlineWidth,
      paddingVertical: 8,
    },
    tab: { flex: 1, alignItems: 'center', gap: 3, minHeight: 52 },
    pill: { paddingVertical: 5, paddingHorizontal: 16, borderRadius: 20 },
    highlight: { backgroundColor: c.pale },
    label: { fontSize: 13, fontWeight: '600' },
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
