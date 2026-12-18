import React, { useRef, useState } from 'react';
import { Alert, FlatList, ScrollView, StyleSheet, Text, TextInput, View } from 'react-native';
import { Copy, RichText } from './RichText';
import type { Message, Session } from './client';
import type { Operations } from './Pairing';
import { Button, c, s } from './design';

type Props = Operations & { session: Session; draft: string; setDraft(value: string): void; back(): void };

export function Conversation({ client, session, snapshot, run, busy, back, draft, setDraft }: Props) {
  const list = useRef<FlatList<Message>>(null);
  const following = useRef(true);
  const [sending, setSending] = useState(false);
  const offset = useRef(0);
  const [showJump, setShowJump] = useState(false);
  const [journal, setJournal] = useState(false);
  const [collapsed, setCollapsed] = useState(false);
  const waiting = snapshot.queue?.messages ?? [];
  function jump(animated: boolean) {
    following.current = true;
    setShowJump(false);
    list.current?.scrollToEnd({ animated });
  }
  const online = snapshot.status === 'online';
  const destinations = session.destinations?.join(', ');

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
        <View style={s.fill}>
          <Text style={s.strong} numberOfLines={2}>
            {session.title || 'New chat'}
          </Text>
          <Text style={s.small}>{[session.agentName, session.status].filter(Boolean).join(' · ')}</Text>
        </View>
        <Button label={journal ? 'Chat' : 'Journal'} tone="secondary" onPress={() => setJournal(!journal)} />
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
      <Text style={[s.small, chat.destinations]}>
        {destinations
          ? 'Also sent to ' + destinations + '. Replies stay in their original threads.'
          : session.destinations
          ? 'No linked channels for this helper.'
          : 'Linked personal channels may receive this conversation.'}
      </Text>
      {journal ? (
        <FlatList
          style={s.fill}
          contentContainerStyle={s.section}
          data={[...(snapshot.entries ?? [])].reverse()}
          keyExtractor={(item) => String(item.sequence)}
          ListEmptyComponent={<Text style={s.small}>No Narad events yet.</Text>}
          ListHeaderComponent={<Text style={s.strong}>Narad journal · newest first</Text>}
          renderItem={({ item }) => (
            <View>
              <Text selectable style={s.strong}>
                #{item.sequence} {item.type}
              </Text>
              <Text selectable style={s.small}>
                {[new Date(item.time).toLocaleTimeString(), item.label, item.run].filter(Boolean).join(' · ')}
              </Text>
            </View>
          )}
        />
      ) : (
        <View style={s.fill}>
          <FlatList
            keyboardShouldPersistTaps="handled"
            ref={list}
            style={s.fill}
            contentContainerStyle={s.section}
            data={snapshot.messages}
            keyExtractor={(item) => item.id}
            onScroll={({ nativeEvent: { contentOffset, contentSize, layoutMeasurement } }) => {
              const nearEnd = contentSize.height - contentOffset.y - layoutMeasurement.height < 96;
              if (nearEnd || contentOffset.y < offset.current) following.current = nearEnd;
              offset.current = contentOffset.y;
              setShowJump(!following.current);
            }}
            onLayout={() => {
              if (following.current) jump(false);
            }}
            onContentSizeChange={() => {
              if (following.current) list.current?.scrollToEnd({ animated: false });
            }}
            ListEmptyComponent={
              <Text style={s.small}>
                {online ? 'Send a message to get started.' : 'Waiting for a connection.'}
              </Text>
            }
            renderItem={({ item }) => {
              const mine = item.role === 'user';
              return (
                <View style={[chat.bubble, mine && chat.mine]}>
                  <Text style={s.small}>
                    {mine ? 'You' : item.role === 'system' ? 'Kautuka' : session.agentName}
                  </Text>
                  {mine ? (
                    <Text selectable style={s.body}>
                      {item.text}
                    </Text>
                  ) : (
                    <RichText text={item.text} />
                  )}
                  {!mine && !!item.text && <Copy text={item.text} label="Copy response" />}
                  {item.pending && (
                    <Text accessibilityLiveRegion="polite" style={s.small}>
                      In progress…
                    </Text>
                  )}
                </View>
              );
            }}
          />
          {showJump && (
            <View style={chat.jump}>
              <Button label="Jump to latest" icon="down" onPress={() => jump(true)} />
            </View>
          )}
        </View>
      )}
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
                label={waiting.length + ' queued · ' + (collapsed ? 'Show' : 'Hide')}
                onPress={() => setCollapsed(!collapsed)}
              />
            </View>
            {client.removeQueued && (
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
            icon="add"
            label="Attach file"
            disabled={!online || busy}
            onPress={() => run(() => client.attach!())}
          />
        )}
        <TextInput
          accessibilityLabel="Message"
          placeholder={session.activeRootRunId ? 'Queue a follow-up' : 'Write a message'}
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

const chat = StyleSheet.create({
  jump: { position: 'absolute', bottom: 8, alignSelf: 'center' },
  queue: { backgroundColor: c.wash, paddingHorizontal: 10, paddingVertical: 4 },
  waiting: { maxHeight: 108 },
  sending: { color: c.blue, paddingHorizontal: 16 },
  files: { gap: 8, padding: 10 },
  header: { marginHorizontal: 16, paddingVertical: 12 },
  bubble: { maxWidth: '94%', alignSelf: 'flex-start', gap: 5 },
  mine: {
    alignSelf: 'flex-end',
    padding: 14,
    backgroundColor: c.pale,
    borderRadius: 18,
    borderBottomRightRadius: 4,
  },
  composer: {
    borderTopColor: c.border,
    borderTopWidth: StyleSheet.hairlineWidth,
    padding: 14,
    alignItems: 'flex-end',
  },
  draft: { maxHeight: 150 },
  destinations: { paddingVertical: 8, paddingHorizontal: 20, backgroundColor: c.wash },
});
