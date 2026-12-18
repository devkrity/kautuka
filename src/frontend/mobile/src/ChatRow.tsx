import React from 'react';
import { ActivityIndicator, Pressable, StyleSheet, Text, View } from 'react-native';
import type { Session } from './client';
import { themed, useDesign } from './design';

export function Avatar({ name, small = false }: { name: string; small?: boolean }) {
  const ui = useStyles();
  const words = name.trim().split(/\s+/);
  const initial = (word: string) => Array.from(word)[0] ?? '';
  const initials = (
    initial(words[0] ?? '') + (words.length > 1 ? initial(words[words.length - 1]!) : '')
  ).toUpperCase();
  const index = Array.from(name).reduce((n, char) => (n * 31 + char.charCodeAt(0)) % 65521, 0) % 5;
  return (
    <View
      importantForAccessibility="no-hide-descendants"
      style={[ui.avatar, small && ui.small, [ui.blue, ui.fern, ui.indigo, ui.ember, ui.plum][index]]}
    >
      <Text maxFontSizeMultiplier={1.2} style={ui.initials}>
        {initials || 'K'}
      </Text>
    </View>
  );
}

function timeLabel(value?: string) {
  if (!value) return '';
  const date = new Date(value);
  if (!Number.isFinite(date.getTime())) return '';
  const now = new Date();
  if (now.toDateString() === date.toDateString())
    return date.toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' });
  now.setDate(now.getDate() - 1);
  if (now.toDateString() === date.toDateString()) return 'Yesterday';
  return date.toLocaleDateString(undefined, {
    month: 'short',
    day: 'numeric',
    year: date.getFullYear() !== new Date().getFullYear() ? 'numeric' : undefined,
  });
}

export function ChatRow({
  session,
  grouped,
  draft,
  disabled,
  onPress,
}: {
  session: Session;
  grouped?: boolean;
  draft?: string;
  disabled: boolean;
  onPress(): void;
}) {
  const { s, c } = useDesign();
  const ui = useStyles();
  const title = session.title || 'Untitled chat';
  const time = timeLabel(session.updatedAt);
  return (
    <Pressable
      accessibilityRole="button"
      accessibilityLabel={'Open ' + title}
      disabled={disabled}
      android_ripple={{ color: '#8195C328' }}
      style={[s.row, ui.row, grouped && ui.grouped, disabled && s.disabled]}
      onPress={onPress}
    >
      {!grouped && <Avatar name={session.agentName} />}
      <View style={s.fill}>
        <View style={s.row}>
          <Text style={[grouped ? s.body : s.strong, s.fill]} numberOfLines={grouped ? 2 : 1}>
            {title}
          </Text>
          {!!time && <Text style={ui.time}>{time}</Text>}
        </View>
        {!grouped || session.status || draft ? (
          <View style={ui.meta}>
            {!!session.activeRootRunId && <ActivityIndicator size={14} color={c.blue} />}
            <Text style={[s.small, !!draft && ui.draft]} numberOfLines={1}>
              {[grouped ? null : session.agentName, session.status, draft ? 'Draft · ' + draft.trim() : null]
                .filter(Boolean)
                .join(' · ')}
            </Text>
          </View>
        ) : null}
      </View>
    </Pressable>
  );
}

const useStyles = themed((c) =>
  StyleSheet.create({
    row: { gap: 12, minHeight: 61, paddingVertical: 8 },
    grouped: { minHeight: 48, paddingVertical: 7 },
    meta: { flexDirection: 'row', alignItems: 'center', gap: 5, marginTop: 3 },
    draft: { color: c.blue },
    time: { fontSize: 12, color: c.muted },
    avatar: { width: 38, height: 38, borderRadius: 19, alignItems: 'center', justifyContent: 'center' },
    small: { width: 32, height: 32, borderRadius: 16 },
    initials: { fontSize: 13, fontWeight: '500', color: c.white },
    blue: { backgroundColor: '#3156A0' },
    fern: { backgroundColor: '#257464' },
    indigo: { backgroundColor: '#62559C' },
    ember: { backgroundColor: '#A74D33' },
    plum: { backgroundColor: '#924967' },
  }),
);
