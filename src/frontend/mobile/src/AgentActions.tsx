import React, { useState, useEffect } from 'react';
import { Alert, Pressable, Text, TextInput, View, StyleSheet } from 'react-native';
import type { Setting, Revision, RevisionChange, MobileClient } from './client';
import type { Operations } from './Pairing';
import { Button, Icon, useDesign } from './design';

type Source = { client: MobileClient; item: Setting };
const styles = StyleSheet.create({
  row: { minHeight: 48, paddingVertical: 6 },
  block: { gap: 6, padding: 12, borderRadius: 12 },
});
function Toggle({
  label,
  hint,
  open,
  onPress,
}: {
  label: string;
  hint?: string;
  open: boolean;
  onPress: () => void;
}) {
  const { s, c } = useDesign();
  return (
    <Pressable
      accessibilityRole="button"
      accessibilityLabel={label}
      accessibilityState={{ expanded: open }}
      style={[s.row, styles.row]}
      onPress={onPress}
    >
      <View style={s.fill}>
        <Text style={s.strong}>{label}</Text>
        {!!hint && (
          <Text style={s.small} numberOfLines={2}>
            {hint}
          </Text>
        )}
      </View>
      <Icon name={open ? 'down' : 'next'} color={c.muted} size={18} />
    </Pressable>
  );
}
function display(value: unknown): string {
  if (value == null) return 'Not set';
  if (typeof value === 'boolean') return value ? 'On' : 'Off';
  if (typeof value === 'string') return value || 'Empty';
  if (Array.isArray(value)) return value.map(display).join(', ') || 'None';
  if (typeof value === 'object')
    return (
      Object.entries(value)
        .map(([k, v]) => k.replace(/([a-z])([A-Z])/g, '$1 $2') + ' · ' + display(v))
        .join('\n') || 'None'
    );
  return String(value);
}
function Changes({ client, item, revision }: Source & { revision: number }) {
  const { s, c } = useDesign();
  const [entries, set] = useState<RevisionChange[] | null>();
  useEffect(() => {
    let live = true;
    client.changes(item, revision).then(
      (x) => {
        if (live) set(x);
      },
      () => {
        if (live) set(null);
      },
    );
    return () => {
      live = false;
    };
  }, [client, item, revision]);
  if (!entries?.length)
    return (
      <Text style={s.small}>
        {entries === undefined
          ? 'Loading changes…'
          : entries === null
          ? 'Could not load changes. Close and reopen to retry.'
          : 'No setting changes recorded.'}
      </Text>
    );
  return (
    <View style={[styles.block, { backgroundColor: c.wash }]}>
      {entries.map((x, i) => (
        <View key={i}>
          <Text style={s.strong}>{x.settingName}</Text>
          <Text selectable style={s.small}>
            Before · {display(x.before)}
          </Text>
          <Text selectable style={s.body}>
            After · {display(x.after)}
          </Text>
        </View>
      ))}
    </View>
  );
}
function History({ client, item }: Source) {
  const { s } = useDesign();
  const [rows, set] = useState<Revision[] | null>();
  const [count, more] = useState(5);
  const [selected, choose] = useState<number>();
  useEffect(() => {
    let live = true;
    client.revisions(item).then(
      (x) => {
        if (live) set(x);
      },
      () => {
        if (live) set(null);
      },
    );
    return () => {
      live = false;
    };
  }, [client, item]);
  if (!rows?.length)
    return (
      <Text style={s.small}>
        {rows === undefined
          ? 'Loading history…'
          : rows === null
          ? 'History unavailable. Check your connection and Gateway version.'
          : 'No revisions recorded.'}
      </Text>
    );
  return (
    <>
      {rows.slice(0, count).map((row) => {
        const n = row.revision;
        const date = new Date(row.createdAt);
        const label = 'Revision ' + n;
        const hint =
          date.toLocaleDateString() +
          ' · ' +
          date.toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' });
        if (n === 1)
          return (
            <View key={n} style={styles.row}>
              <Text style={s.strong}>Agent created</Text>
              <Text style={s.small}>{hint}</Text>
            </View>
          );
        return (
          <View key={n}>
            <Toggle
              label={label}
              hint={[hint, row.changedSettingNames.join(', ')].filter(Boolean).join('\n')}
              open={selected === n}
              onPress={() => choose(selected === n ? undefined : n)}
            />
            {selected === n && <Changes client={client} item={item} revision={n} />}
          </View>
        );
      })}
      {rows.length > count && (
        <Button tone="secondary" label="Older revisions" onPress={() => more(count + 5)} />
      )}
    </>
  );
}
export function AgentActions({
  client,
  item,
  dirty,
  busy,
  run,
}: Source & Pick<Operations, 'run' | 'busy'> & { dirty: boolean }) {
  const { s } = useDesign();
  const [panel, select] = useState('');
  const [name, rename] = useState(item.title + ' copy');
  const [created, success] = useState('');
  const copyName = name.trim();
  return (
    <>
      <Toggle
        label="Revision history"
        open={panel === 'history'}
        onPress={() => select(panel === 'history' ? '' : 'history')}
      />
      {panel === 'history' && <History client={client} item={item} />}
      {item.options.some((o) => o.id === 'duplicate') && (
        <Toggle
          label="Duplicate agent"
          open={panel === 'copy'}
          onPress={() => {
            success('');
            select(panel === 'copy' ? '' : 'copy');
          }}
        />
      )}
      {panel === 'copy' &&
        (dirty ? (
          <Text style={s.small}>Save your changes before making a copy.</Text>
        ) : (
          <>
            <Text style={s.small}>
              Keep the model, instructions and persona. Start fresh with no tools, files or conversations.
            </Text>
            <TextInput
              accessibilityLabel="Copy name"
              value={name}
              onChangeText={rename}
              style={s.input}
              selectTextOnFocus
            />
            <Button
              label="Create copy"
              disabled={busy || !copyName || copyName.toLowerCase() === item.title.toLowerCase()}
              onPress={() =>
                Alert.alert('Create personal agent?', copyName, [
                  { text: 'Cancel', style: 'cancel' },
                  {
                    text: 'Create',
                    onPress: () =>
                      run(async () => {
                        await client.configure(item, 'duplicate', { copyName });
                        select('');
                        success(copyName);
                      }),
                  },
                ])
              }
            />
          </>
        ))}
      {!!created && (
        <Text accessibilityLiveRegion="polite" style={s.small}>
          Created {created}. Find it in More → Agents.
        </Text>
      )}
    </>
  );
}
