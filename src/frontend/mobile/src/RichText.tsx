import React, { memo } from 'react';
import { Alert, Linking, NativeModules, Pressable, ScrollView, StyleSheet, Text, View } from 'react-native';
import { marked, type Token } from 'marked';
import { Icon, useDesign, themed } from './design';
import { useStreamText } from './streamText';

export function Copy({ text, label }: { text: string; label: string }) {
  const { c } = useDesign();
  const md = useStyles();
  const [copied, setCopied] = React.useState(false);
  React.useEffect(() => {
    if (!copied) return;
    const timer = setTimeout(() => setCopied(false), 1600);
    return () => clearTimeout(timer);
  }, [copied]);
  return (
    <Pressable
      accessibilityRole="button"
      accessibilityLabel={label}
      style={md.copy}
      onPress={() => {
        NativeModules.Kautuka.copyText(text);
        setCopied(true);
      }}
    >
      <Icon name={copied ? 'check' : 'copy'} size={18} color={copied ? c.green : c.muted} />
    </Pressable>
  );
}

// Marked can change an earlier token when a later line closes a fence, list
// or reference. Commit only independent paragraphs during a live reply.
// An ambiguous block and everything after it stay literal until completion.
export const StreamingRichText = memo(function PartialMessage({ text }: { text: string }) {
  const shown = useStreamText(text);
  const md = useStyles();
  const { s } = useDesign();
  const end = shown.lastIndexOf('\n\n');
  const prefix = end < 0 ? '' : shown.slice(0, end + 2);
  const { blocks, offset } = React.useMemo(() => {
    const completed: React.ReactNode[] = [];
    let start = 0;
    while (start < prefix.length) {
      const boundary = prefix.indexOf('\n\n', start);
      if (boundary < 0) break;
      const paragraph = prefix.slice(start, boundary);
      if (/^(?:[ \t]|[-+>~]|\*\s|\d+[.)]\s)|[`[<|\r]/m.test(paragraph)) break;
      if (paragraph.trim()) completed.push(<RichText key={start} text={paragraph} inert />);
      start = boundary + 2;
    }
    return { blocks: completed, offset: start };
  }, [prefix]);
  return (
    <View
      style={md.body}
      testID={NativeModules.Kautuka?.streamDiagnostics ? 'stream-prefix-' + shown.length : undefined}
    >
      {blocks}
      {offset < shown.length && <Text style={s.body}>{shown.slice(offset)}</Text>}
    </View>
  );
});

export const RichText = memo(function FormattedMessage({
  text,
  inert = false,
}: {
  text: string;
  inert?: boolean;
}) {
  const md = useStyles();
  const { s } = useDesign();
  function inline(tokens: Token[]): React.ReactNode {
    return tokens.map((t, i) => {
      const children = 'tokens' in t && t.tokens ? inline(t.tokens) : 'text' in t ? t.text : t.raw;
      switch (t.type) {
        case 'br':
          return '\n';
        case 'strong':
          return (
            <Text key={i} style={md.bold}>
              {children}
            </Text>
          );
        case 'em':
          return (
            <Text key={i} style={md.italic}>
              {children}
            </Text>
          );
        case 'del':
          return (
            <Text key={i} style={md.strike}>
              {children}
            </Text>
          );
        case 'codespan':
          return (
            <Text key={i} style={md.mono}>
              {children}
            </Text>
          );
        case 'link':
          if (!inert && /^https?:\/\/[^\s]+$/i.test(t.href))
            return (
              <Text
                key={i}
                accessibilityRole="link"
                style={md.link}
                onPress={() =>
                  Alert.alert('Open in browser?', t.href, [
                    { text: 'Cancel' },
                    {
                      text: 'Open',
                      onPress: () => Linking.openURL(t.href).catch(() => Alert.alert('Could not open link')),
                    },
                  ])
                }
              >
                {children}
              </Text>
            );
          return children;
        default:
          return children;
      }
    });
  }
  function blocks(tokens: Token[]): React.ReactNode {
    return tokens.map((t, i) => {
      switch (t.type) {
        case 'space':
        case 'def':
          return null;
        case 'hr':
          return <View key={i} style={md.rule} />;
        case 'code':
          return (
            <View key={i} style={md.box}>
              {!inert && <Copy label="Copy code" text={t.text} />}
              <ScrollView horizontal>
                <Text selectable style={[s.body, md.mono]}>
                  {t.text}
                </Text>
              </ScrollView>
            </View>
          );
        case 'blockquote':
          return (
            <View key={i} style={md.quote}>
              {blocks(t.tokens ?? [])}
            </View>
          );
        case 'list':
          return (
            <View key={i}>
              {t.items.map((item: { tokens: Token[]; task?: boolean; checked?: boolean }, n: number) => (
                <View style={md.row} key={n}>
                  <Text style={s.body}>
                    {item.task ? (item.checked ? '☑' : '☐') : t.ordered ? Number(t.start) + n + '.' : '•'}
                  </Text>
                  <View style={s.fill}>{blocks(item.tokens)}</View>
                </View>
              ))}
            </View>
          );
        case 'table':
          return (
            <ScrollView horizontal key={i}>
              <View>
                {[t.header, ...t.rows].map((row, n) => (
                  <View key={n} style={md.row}>
                    {row.map((cell: { tokens: Token[] }, j: number) => (
                      <Text selectable key={j} style={[s.body, md.cell, !n && md.bold]}>
                        {inline(cell.tokens)}
                      </Text>
                    ))}
                  </View>
                ))}
              </View>
            </ScrollView>
          );
        default:
          return (
            <Text key={i} selectable style={[s.body, t.type === 'heading' && md.heading]}>
              {'tokens' in t && t.tokens ? inline(t.tokens) : t.raw}
            </Text>
          );
      }
    });
  }
  try {
    return <View style={md.body}>{blocks(marked.lexer(text))}</View>;
  } catch {
    return (
      <Text selectable style={s.body}>
        {text}
      </Text>
    );
  }
});
const useStyles = themed((c) =>
  StyleSheet.create({
    copy: { width: 44, height: 44, alignItems: 'center', justifyContent: 'center' },
    body: { gap: 8 },
    bold: { fontWeight: '700' },
    italic: { fontStyle: 'italic' },
    strike: { textDecorationLine: 'line-through' },
    heading: { fontSize: 17, fontWeight: '600', lineHeight: 23 },
    mono: { fontFamily: 'monospace', fontSize: 13, lineHeight: 20, backgroundColor: c.wash },
    box: { padding: 10, backgroundColor: c.wash, borderRadius: 10, gap: 6 },
    link: { fontWeight: '600', color: c.blue, paddingVertical: 6 },
    row: { flexDirection: 'row', gap: 6 },
    cell: { width: 145, padding: 6, borderWidth: 0.5, borderColor: c.border },
    quote: { paddingLeft: 10, borderLeftWidth: 3, borderColor: c.blue, gap: 5 },
    rule: { height: 1, backgroundColor: c.border },
  }),
);
