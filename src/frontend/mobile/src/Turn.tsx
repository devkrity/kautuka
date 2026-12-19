import React, { useState } from 'react';
import { ActivityIndicator, Pressable, StyleSheet, Text, View } from 'react-native';
import { AgentAvatar } from './ChatRow';
import type { AgentIdentity, Message } from './client';
import { Icon, useDesign, themed } from './design';
import { Copy, RichText, StreamingRichText } from './RichText';
import { useStreamText } from './streamText';

function stamp(time?: string) {
  if (!time) return '';
  const date = new Date(time);
  if (!Number.isFinite(date.getTime())) return '';
  const today = date.toDateString() === new Date().toDateString();
  return (
    (today ? '' : date.toLocaleDateString() + ' · ') +
    date.toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' })
  );
}

function Activity({ item }: { item: Message }) {
  const { c, s } = useDesign();
  const ui = useStyles();
  const [expanded, setExpanded] = useState<boolean>();
  const actions = item.actions ?? [];
  const live =
    item.stage === 'Working…' || item.stage === 'Finishing…' || item.stage === 'Waiting for input' || item.pending;
  const open = expanded ?? !!live;
  if (!actions.length && !item.stage && !item.pending) return null;
  return (
    <View style={ui.activity}>
      <Pressable
        accessibilityRole="button"
        disabled={!actions.length}
        accessibilityState={{ expanded: open }}
        onPress={() => setExpanded(!open)}
        style={ui.line}
      >
        {live ? (
          <ActivityIndicator size="small" color={c.blue} />
        ) : (
          <Icon name={item.stage ? 'down' : 'check'} color={item.stage ? c.muted : c.green} size={16} />
        )}
        <Text accessibilityLiveRegion="polite" style={ui.caption}>
          {item.stage ?? (item.pending ? 'Responding…' : 'Activity')}
          {actions.length ? ' · ' + actions.length + (actions.length === 1 ? ' step' : ' steps') : ''}
        </Text>
        {!!actions.length && <Icon name={open ? 'down' : 'next'} color={c.muted} size={16} />}
      </Pressable>
      {open &&
        actions.map((step) => {
          const active = step.status === 'active' && live;
          const failed = ['failed', 'error', 'cancelled'].includes(step.status);
          return (
            <View style={ui.line} key={step.id}>
              <Text style={[ui.mark, failed && ui.failed]}>
                {failed ? '!' : active ? '●' : step.status === 'active' ? '–' : '✓'}
              </Text>
              <Text style={[s.small, s.fill]}>
                {step.label}
                {failed ? ' · ' + step.status : ''}
              </Text>
              <Text style={ui.meta}>{stamp(step.time)}</Text>
            </View>
          );
        })}
    </View>
  );
}

// Keep layout work bounded even when a model spends hundreds of deltas
// thinking. Prefer a whole-word boundary and never split a surrogate pair.
function reasoningPreview(text: string) {
  const tail = text.slice(-120).replace(/\s+/g, ' ');
  if (text.length <= 120) return tail;
  const space = tail.indexOf(' ');
  const start = space >= 0 && space < 24 ? space + 1 : /^[\udc00-\udfff]/.test(tail) ? 1 : 0;
  return '… ' + tail.slice(start);
}

function LiveReasoning({ text }: { text: string }) {
  return <>{useStreamText(text)}</>;
}

function Reasoning({ text, live }: { text: string; live: boolean }) {
  const { s, c } = useDesign();
  const ui = useStyles();
  const [open, setExpanded] = useState(false);
  return (
    <View style={ui.reasoning}>
      <Pressable
        accessibilityRole="button"
        accessibilityLabel="Reasoning"
        accessibilityState={{ expanded: open }}
        onPress={() => setExpanded(!open)}
        style={[ui.line, ui.reasoningHeader]}
      >
        <Text style={[ui.caption, s.fill]}>Reasoning</Text>
        <Icon name={open ? 'down' : 'next'} color={c.muted} size={16} />
      </Pressable>
      <Text style={s.small} selectable={open} numberOfLines={open || live ? undefined : 2}>
        {live && !open ? reasoningPreview(text) : live ? <LiveReasoning text={text} /> : text}
      </Text>
    </View>
  );
}

function Usage({ usage }: { usage: NonNullable<Message['usage']> }) {
  const ui = useStyles();
  const { promptTokens: input, completionTokens: output, totalTokens, elapsedMs } = usage;
  const total = totalTokens ?? (input != null && output != null ? input + output : undefined);
  const parts = [
    total != null ? total.toLocaleString() + ' tokens' : '',
    input != null ? input.toLocaleString() + ' in' : '',
    output != null ? output.toLocaleString() + ' out' : '',
    elapsedMs != null ? (elapsedMs / 1000).toFixed(1) + 's' : '',
  ].filter(Boolean);
  return parts.length ? <Text style={[ui.meta, ui.grow]}>{parts.join(' · ')}</Text> : null;
}

export const Turn = React.memo(
  function TurnContent({ item, name, agent }: { item: Message; name: string; agent?: AgentIdentity }) {
    const { c, s } = useDesign();
    const ui = useStyles();
    const mine = item.role === 'user';
    const streaming = item.role === 'assistant' && !!item.pending;
    const message = (
      <View style={[ui.bubble, mine && ui.mine]}>
        {!mine && (
          <View style={ui.line}>
            {item.role === 'assistant' && <AgentAvatar agent={agent} size={24} />}
            <Text style={ui.caption}>{item.role === 'system' ? 'Kautuka' : name}</Text>
            <Text style={ui.meta}>{stamp(item.time)}</Text>
          </View>
        )}
        {mine ? (
          <>
            <Text selectable style={s.body}>
              {item.text}
            </Text>
            {!!item.time && <Text style={[ui.meta, ui.trailing]}>{stamp(item.time)}</Text>}
          </>
        ) : (
          <>
            {item.role === 'assistant' && !!item.reasoning && (
              <Reasoning key={'reasoning:' + item.id} text={item.reasoning} live={!!item.reasoningLive} />
            )}
            {!!item.text &&
              (streaming ? (
                <StreamingRichText key={item.id} text={item.text} />
              ) : (
                <RichText text={item.text} />
              ))}
          </>
        )}
      </View>
    );
    return (
      <View style={ui.turn}>
        {mine && message}
        <Activity item={item} />
        {!mine && (!!item.text || !!item.reasoning) && message}
        {!!item.failure && (
          <Text accessibilityRole="alert" selectable style={[ui.bubble, s.body, { color: c.red, backgroundColor: c.danger }]}>
            {item.failure}
          </Text>
        )}
        {((!mine && !streaming && !!item.text) || item.usage) && (
          <View style={ui.line}>
            {!mine && !streaming && !!item.text && <Copy text={item.text} label="Copy response" />}
            {item.usage && <Usage usage={item.usage} />}
          </View>
        )}
      </View>
    );
  },
  (a, b) =>
    a.name === b.name &&
    a.agent === b.agent &&
    a.item.id === b.item.id &&
    a.item.text === b.item.text &&
    a.item.reasoning === b.item.reasoning &&
    a.item.reasoningLive === b.item.reasoningLive &&
    a.item.pending === b.item.pending &&
    a.item.time === b.item.time &&
    a.item.role === b.item.role &&
    a.item.stage === b.item.stage &&
    a.item.failure === b.item.failure &&
    a.item.usage === b.item.usage &&
    JSON.stringify(a.item.actions) === JSON.stringify(b.item.actions),
);

const useStyles = themed((c) =>
  StyleSheet.create({
    turn: { gap: 4 },
    trailing: { alignSelf: 'flex-end' },
    line: { flexDirection: 'row', alignItems: 'center', gap: 7, minHeight: 22 },
    bubble: { gap: 4 },
    mine: {
      maxWidth: '89%',
      alignSelf: 'flex-end',
      paddingHorizontal: 14,
      paddingVertical: 9,
      backgroundColor: c.pale,
      borderRadius: 20,
      borderBottomRightRadius: 4,
    },
    reasoningHeader: { minHeight: 44 },
    reasoning: {
      backgroundColor: c.wash,
      borderRadius: 14,
      paddingHorizontal: 12,
      paddingBottom: 10,
      marginVertical: 3,
    },
    activity: { borderLeftWidth: 2, borderColor: c.border, paddingLeft: 10, gap: 3, marginVertical: 4 },
    caption: { fontSize: 13, fontWeight: '500', color: c.muted, flexShrink: 1 },
    meta: { fontSize: 12, color: c.muted },
    grow: { flexShrink: 1 },
    mark: { width: 16, textAlign: 'center', color: c.green },
    failed: { color: c.red },
  }),
);
