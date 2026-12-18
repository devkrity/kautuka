import React, { useRef, useState } from 'react';
import { Alert, FlatList, ScrollView, StyleSheet, Text, TextInput, View } from 'react-native';
import type { Message, Session } from './client';
import type { Operations } from './Pairing';
import { Button, c, s } from './design';

type Props = Operations & { session: Session; back(): void };

export function Conversation({ client, session, snapshot, run, busy, back }: Props) {
  const [draft, setDraft] = useState('');
  const list = useRef<FlatList<Message>>(null);
  const following = useRef(true);
  const online = snapshot.status === 'online';
  const destinations = session.destinations?.join(', ');

  function send() {
    const text = draft.trim();
    if (!online || !text || busy) return;
    run(async () => {
      if (client.getSnapshot().activeSessionId !== session.id) return;
      following.current = true;
      await client.send(text);
      setDraft('');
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
          : session.destinations ? 'No linked channels for this helper.' : 'Linked personal channels may receive this conversation.'}
      </Text>
      <FlatList
        ref={list}
        style={s.fill}
        contentContainerStyle={s.section}
        data={snapshot.messages}
        keyExtractor={(item) => item.id}
        onScroll={({ nativeEvent: { contentOffset, contentSize, layoutMeasurement } }) => {
          following.current = contentSize.height - contentOffset.y - layoutMeasurement.height < 96;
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
              <Text selectable style={s.body}>
                {item.text}
              </Text>
              {item.pending && (
                <Text accessibilityLiveRegion="polite" style={s.small}>
                  In progress…
                </Text>
              )}
            </View>
          );
        }}
      />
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
          placeholder="Write a message"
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
