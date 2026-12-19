import React, { useRef, useState } from 'react';
import { Alert, FlatList, ScrollView, StyleSheet, Text, TextInput, View } from 'react-native';
import { AgentAvatar } from './ChatRow';
import { Turn } from './Turn';
import type { Message, Session } from './client';
import type { Operations } from './Pairing';
import { Button, Icon, useDesign, themed } from './design';

type Props = Operations & {
  focusPrompt?: boolean;
  session: Session;
  draft: string;
  setDraft(value: string): void;
  back(): void;
};

export function Conversation({
  focusPrompt,
  client,
  session,
  snapshot,
  run,
  busy,
  back,
  draft,
  setDraft,
}: Props) {
  const { c, s } = useDesign();
  const chat = useStyles();
  const agent = snapshot.agents.find((a) => a.id === session.agentId);
  const list = useRef<FlatList<Message>>(null);

  const [sending, setSending] = useState(false);
  const [loadingOlder, setLoadingOlder] = useState(false);

  const [showJump, setShowJump] = useState(false);

  const [collapsed, setCollapsed] = useState(true);
  const waiting = snapshot.queue?.messages ?? [];
  function jump(animated: boolean) {
    list.current?.scrollToOffset({ offset: 0, animated });
  }
  const data = [
    ...snapshot.messages,
    ...(snapshot.outgoing ?? []).map((item) => ({
      ...item,
      stage: waiting.some((q) => q.id === item.root) ? 'Queued' : 'Sent · waiting for agent',
    })),
  ].reverse();
  const online = snapshot.status === 'online';
  const destinations = session.destinations?.join(', ');
  const canPage = snapshot.hasOlder && !!client.loadOlder;

  function loadOlder() {
    if (!online || busy || loadingOlder) return;
    run(async () => {
      const current = client.getSnapshot();
      if (current.activeSessionId !== session.id || current.status !== 'online' || !current.hasOlder) return;
      setLoadingOlder(true);
      try {
        await client.loadOlder?.();
      } finally {
        setLoadingOlder(false);
      }
    });
  }

  function send() {
    const text = draft.trim();
    if (!online || !text || busy) return;
    run(async () => {
      if (client.getSnapshot().activeSessionId !== session.id) return;
      setSending(true);
      try {
        await client.send(text);
        setDraft('');
        jump(false);
      } finally {
        setSending(false);
      }
    });
  }

  return (
    <View style={s.fill}>
      <View style={[s.row, chat.header]}>
        <Button compact label="Back to chats" icon="back" onPress={back} tone="secondary" />
        <AgentAvatar agent={agent} size={32} />
        <View style={s.fill}>
          <Text style={s.strong} numberOfLines={1}>
            {session.title || 'New chat'}
          </Text>
          <Text numberOfLines={1} style={s.small}>
            {[session.agentName, session.status].filter(Boolean).join(' · ')}
          </Text>
        </View>

        {session.activeRootRunId && client.stopRun && (
          <Button
            label="Stop"
            tone="danger"
            disabled={!online || busy}
            onPress={() =>
              Alert.alert('Stop this run?', session.title, [
                { text: 'Cancel', style: 'cancel' },
                {
                  text: 'Stop',
                  onPress: () => {
                    if (
                      client.getSnapshot().sessions.find((item) => item.id === session.id)
                        ?.activeRootRunId === session.activeRootRunId
                    ) {
                      run(() => client.stopRun!());
                    }
                  },
                },
              ])
            }
          />
        )}
      </View>
      {destinations ? (
        <View style={[s.row, chat.destinations]}>
          <Icon name="share" size={16} color={c.muted} />
          <Text style={[chat.mirror, s.fill]}>Also sent to {destinations}</Text>
        </View>
      ) : !session.destinations ? (
        <Text style={[chat.mirror, chat.destinations]}>Linked channels may receive this conversation.</Text>
      ) : null}
      <View style={s.fill}>
        <FlatList
          inverted
          keyboardShouldPersistTaps="handled"
          ref={list}
          style={s.fill}
          contentContainerStyle={[s.section, !snapshot.messages.length && chat.start]}
          data={data}
          keyExtractor={(item) => item.id}
          maintainVisibleContentPosition={{ minIndexForVisible: 0, autoscrollToTopThreshold: 12 }}
          scrollEventThrottle={32}
          onScroll={({ nativeEvent }) => setShowJump(nativeEvent.contentOffset.y > 12)}
          ListFooterComponent={
            canPage ? (
              <View style={chat.older}>
                <Button
                  tone="secondary"
                  label={loadingOlder ? 'Loading older messages…' : 'Load older messages'}
                  disabled={!online || busy || loadingOlder}
                  onPress={loadOlder}
                />
              </View>
            ) : undefined
          }
          ListEmptyComponent={
            canPage ? undefined : (
              <View style={chat.welcome}>
                <AgentAvatar agent={agent} />
                <Text style={s.heading}>{session.agentName}</Text>
                <Text style={s.small}>
                  {online ? 'Send a message to get started.' : 'Waiting for a connection.'}
                </Text>
              </View>
            )
          }
          renderItem={({ item }) => <Turn agent={agent} item={item} name={session.agentName} />}
        />
        {showJump && (
          <View style={chat.jump}>
            <Button compact label="Jump to latest" icon="down" onPress={() => jump(true)} />
          </View>
        )}
      </View>
      {snapshot.queueError && <Text style={s.small}>Could not refresh waiting messages.</Text>}
      {!!snapshot.queue?.maintenanceMessage && (
        <Text style={s.small}>{snapshot.queue.maintenanceMessage}</Text>
      )}
      {!!waiting.length && (
        <View style={chat.queue}>
          <View style={s.row}>
            <View style={s.fill}>
              <Button
                tone="secondary"
                icon={collapsed ? 'next' : 'down'}
                label={waiting.length + ' queued'}
                onPress={() => setCollapsed(!collapsed)}
              />
            </View>
            {!collapsed && client.removeQueued && (
              <Button
                label="Clear queue"
                tone="danger"
                disabled={busy || !online || snapshot.queueError}
                onPress={() => {
                  const throughOrder = snapshot.queue!.throughOrder;
                  Alert.alert('Remove these waiting messages?', 'The current run will continue.', [
                    { text: 'Cancel' },
                    {
                      text: 'Clear queue',
                      onPress: () => {
                        if (client.getSnapshot().activeSessionId === session.id)
                          run(() => client.removeQueued!({ throughOrder }));
                      },
                    },
                  ]);
                }}
              />
            )}
          </View>
          {!collapsed && (
            <ScrollView style={chat.waiting} keyboardShouldPersistTaps="handled">
              {waiting.map((item, i) => (
                <View style={s.row} key={item.id}>
                  <Text selectable style={[s.body, s.fill]}>
                    {i + 1}. {item.content}
                  </Text>
                  {client.removeQueued && (
                    <Button
                      label="Remove"
                      tone="secondary"
                      disabled={busy || !online || snapshot.queueError}
                      onPress={() => run(() => client.removeQueued!({ messageId: item.id }))}
                    />
                  )}
                </View>
              ))}
            </ScrollView>
          )}
        </View>
      )}
      {client.download && !!snapshot.attachments?.length && (
        <View>
          <ScrollView horizontal keyboardShouldPersistTaps="handled" contentContainerStyle={chat.files}>
            {snapshot.attachments.map((file) => (
              <Button
                key={file.id}
                tone="secondary"
                disabled={!online || busy}
                label={file.name}
                onPress={() => run(() => client.download!(file.id))}
              />
            ))}
          </ScrollView>
        </View>
      )}
      {!!snapshot.queuedFiles?.length && (
        <View>
          <ScrollView horizontal contentContainerStyle={chat.files}>
            {snapshot.queuedFiles.map((file) => (
              <Button
                key={file.id}
                label={'Remove ' + file.name}
                tone="secondary"
                disabled={busy}
                onPress={() => client.removeFile?.(file.id)}
              />
            ))}
          </ScrollView>
        </View>
      )}
      {sending && (
        <Text accessibilityLiveRegion="polite" style={chat.sending}>
          Sending…
        </Text>
      )}
      <View style={[s.row, chat.composer]}>
        {client.attach && (
          <Button
            compact
            tone="secondary"
            icon="file"
            label="Attach file"
            disabled={!online || busy}
            onPress={() => run(() => client.attach!())}
          />
        )}
        <TextInput
          autoFocus={focusPrompt}
          accessibilityLabel="Message"
          placeholder={session.activeRootRunId ? 'Queue a follow-up' : 'Message ' + session.agentName}
          placeholderTextColor={c.muted}
          multiline
          style={[s.input, s.fill, chat.draft]}
          editable={!busy}
          value={draft}
          onChangeText={setDraft}
        />
        <Button
          compact
          icon="send"
          label="Send message"
          onPress={send}
          disabled={!online || busy || !draft.trim()}
        />
      </View>
    </View>
  );
}

const useStyles = themed((c) =>
  StyleSheet.create({
    start: { flexGrow: 1, justifyContent: 'center' },
    welcome: { alignItems: 'center', gap: 8 },
    older: { alignItems: 'center', paddingVertical: 6 },
    jump: { position: 'absolute', bottom: 8, alignSelf: 'center' },
    queue: { backgroundColor: c.wash, paddingHorizontal: 10, paddingVertical: 4 },
    waiting: { maxHeight: 108 },
    sending: { color: c.blue, paddingHorizontal: 16 },
    files: { gap: 8, padding: 10 },
    header: { paddingLeft: 4, paddingRight: 16, paddingVertical: 4, gap: 8 },
    composer: {
      backgroundColor: c.wash,
      padding: 5,
      borderRadius: 29,
      marginHorizontal: 12,
      marginVertical: 9,
      gap: 2,
      alignItems: 'flex-end',
    },
    draft: {
      maxHeight: 144,
      backgroundColor: 'transparent',
      borderWidth: 0,
      paddingHorizontal: 6,
      paddingVertical: 11,
      minHeight: 48,
      lineHeight: 21,
    },
    destinations: { paddingHorizontal: 20, paddingBottom: 7, gap: 6 },
    mirror: { fontSize: 12, lineHeight: 17, color: c.muted },
  }),
);
