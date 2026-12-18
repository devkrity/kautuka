import React from 'react';
import { Pressable, ScrollView, StyleSheet, Text, View } from 'react-native';
import type { Session, Snapshot } from './client';
import { AgentAvatar } from './ChatRow';
import { Icon, useDesign } from './design';

export type AskRequest = { text: string; pairing: string; agent?: string; session?: string };

export function canContinue(item: Session) {
  return item.resumable !== false && item.status !== 'Unavailable';
}

// Keep the dialog inside the activity's protected window.
export function AskPicker({
  request,
  agents,
  sessions,
  disabled,
  choose,
  browse,
  cancel,
}: {
  request: AskRequest;
  agents: Snapshot['agents'];
  sessions: Session[];
  disabled: boolean;
  choose: (id: string, session?: Session) => void;
  browse: () => void;
  cancel: () => void;
}) {
  const { s, c } = useDesign();
  const last = request.agent
    ? sessions.find(
        (item) => item.agentId === request.agent && item.id === request.session && canContinue(item),
      )
    : sessions.find((item) => canContinue(item) && agents.some((a) => a.id === item.agentId));
  const agent = agents.find((a) => a.id === (request.agent ?? last?.agentId));
  const action = (title: string, icon: React.ReactNode, press: () => void, detail?: string) => (
    <Pressable
      accessibilityRole="button"
      accessibilityLabel={title}
      accessibilityHint={detail}
      disabled={disabled}
      android_ripple={{ color: '#8295B22B' }}
      onPress={press}
      style={[s.row, styles.action, disabled && s.disabled]}
    >
      <View style={styles.icon}>{icon}</View>
      <View style={s.fill}>
        <Text style={s.strong}>{title}</Text>
        {!!detail && (
          <Text style={s.small} numberOfLines={3}>
            {detail}
          </Text>
        )}
      </View>
    </Pressable>
  );
  return (
    <View style={styles.overlay} accessibilityViewIsModal>
      <Pressable accessible={false} style={StyleSheet.absoluteFill} onPress={cancel} />
      <View style={[styles.dialog, { backgroundColor: c.surface }]}>
        <ScrollView keyboardShouldPersistTaps="handled" bounces={false}>
          <Text accessibilityRole="header" style={[s.hero, styles.title]}>
            Choose agent and chat
          </Text>
          {agent &&
            last &&
            action(
              'Continue with ' + agent.name,
              <AgentAvatar agent={agent} size={34} />,
              () => choose(agent.id, last),
              [last.title || 'Untitled chat', last.destinations?.join(', ')].filter(Boolean).join(' · '),
            )}
          {agent && action('New chat with ' + agent.name, <Icon name="compose" />, () => choose(agent.id))}
          {action(
            agent ? 'Choose another agent or chat' : 'Choose an agent and chat',
            <Icon name="agents" />,
            browse,
          )}
          <Pressable
            accessibilityRole="button"
            accessibilityLabel="Cancel"
            onPress={cancel}
            style={styles.cancel}
          >
            <Text style={[s.strong, { color: c.blue }]}>Cancel</Text>
          </Pressable>
        </ScrollView>
      </View>
    </View>
  );
}
const styles = StyleSheet.create({
  overlay: {
    ...StyleSheet.absoluteFill,
    backgroundColor: '#00000065',
    alignItems: 'center',
    justifyContent: 'center',
    padding: 22,
    zIndex: 12,
  },
  dialog: { width: '100%', maxWidth: 390, maxHeight: '95%', borderRadius: 26, overflow: 'hidden' },
  action: { minHeight: 56, paddingHorizontal: 20, paddingVertical: 12, gap: 14 },
  title: { paddingHorizontal: 24, paddingTop: 22, paddingBottom: 12 },
  icon: { width: 34, alignItems: 'center' },
  cancel: { alignSelf: 'flex-end', paddingHorizontal: 24, paddingVertical: 17, minHeight: 48 },
});
