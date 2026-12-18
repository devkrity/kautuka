import React, { useEffect, useState } from 'react';
import { Alert, Text, TextInput, View } from 'react-native';
import type { Decision, Setting } from './client';
import type { Operations } from './Pairing';
import { Button, c, s } from './design';

function confirm(label: string, detail: string | undefined, apply: () => void) {
  if (!detail) return apply();
  Alert.alert(label, detail, [
    { text: 'Cancel', style: 'cancel' },
    { text: 'Confirm', onPress: apply },
  ]);
}

const titles = {
  approval: 'Permission',
  network: 'Network access',
  workflow: 'Review',
  device: 'Phone pairing',
};

export function Review({ item, client, snapshot, busy, run }: Operations & { item: Decision }) {
  const [reason, setReason] = useState('');
  const [now, setNow] = useState(Date.now);
  const expires = item.expiresAt ? Date.parse(item.expiresAt) : undefined;
  const expired = expires !== undefined && !(expires > now);
  useEffect(() => {
    if (!expires || expired) return;
    const timer = setTimeout(
      () => setNow(Date.now()),
      Math.min(2_147_483_647, Math.max(0, expires - Date.now())),
    );
    return () => clearTimeout(timer);
  }, [expires, expired, now]);

  return (
    <View style={s.card}>
      <Text style={s.small}>{[titles[item.kind], item.agentName].filter(Boolean).join(' · ')}</Text>
      <Text accessibilityRole="header" style={s.heading}>
        {item.title}
      </Text>
      <Text selectable style={s.body}>
        {item.detail}
      </Text>
      {expired ? (
        <Text style={s.small}>This request is no longer available.</Text>
      ) : (
        <>
          {!!expires && <Text style={s.small}>Expires {new Date(expires).toLocaleString()}</Text>}
          {item.actions.some((action) => action.reasonRequired) && (
            <TextInput
              placeholder="Add a reason"
              placeholderTextColor={c.muted}
              accessibilityLabel="Reason"
              multiline
              style={s.input}
              value={reason}
              onChangeText={setReason}
            />
          )}
          {item.actions.map((action) => (
            <Button
              key={action.id}
              label={action.label}
              tone="secondary"
              disabled={busy || snapshot.status !== 'online' || (action.reasonRequired && !reason.trim())}
              onPress={() =>
                confirm(action.label, action.confirm, () =>
                  run(async () => {
                    const current = client.getSnapshot();
                    if (
                      current.status !== 'online' ||
                      !current.decisions.includes(item) ||
                      (expires && Date.now() >= expires)
                    ) {
                      await client.refresh();
                      return;
                    }
                    await client.decide(item, action.id, reason.trim() || undefined);
                  }),
                )
              }
            />
          ))}
          {!item.actions.length && (
            <Text style={s.small}>Waiting for someone with permission to review this.</Text>
          )}
        </>
      )}
    </View>
  );
}

export function Preference({ item, client, snapshot, busy, run }: Operations & { item: Setting }) {
  const [expanded, setExpanded] = useState(false);
  const [values, setValues] = useState<Record<string, string>>({});
  const fields = item.fields ?? [];
  const read = (field: (typeof fields)[number]) =>
    values[field.id] ?? (field.type === 'secret' ? '' : field.value ?? '');
  const invalid = fields.some((field) => field.required && !read(field).trim());
  function close() {
    setExpanded(false);
    setValues({});
  }
  return (
    <View style={s.card}>
      <Text style={s.strong}>{item.title}</Text>
      {!!item.detail && <Text style={s.small}>{item.detail}</Text>}
      {item.options.length > 0 && (
        <Button
          tone="secondary"
          label={expanded ? 'Close options' : 'Show options'}
          onPress={() => (expanded ? close() : setExpanded(true))}
        />
      )}
      {expanded &&
        fields.map((field) => (
          <View key={field.id}>
            <Text style={s.small}>
              {field.label}
              {field.required && ' *'}
            </Text>
            {field.choices ? (
              field.choices.map((choice) => (
                <Button
                  key={choice.id}
                  label={(choice.id === read(field) ? '✓ ' : '') + choice.label}
                  tone={choice.id === read(field) ? 'primary' : 'secondary'}
                  onPress={() => setValues((previous) => ({ ...previous, [field.id]: choice.id }))}
                  disabled={busy}
                />
              ))
            ) : (
              <TextInput
                accessibilityLabel={field.label}
                multiline={field.id === 'prompt'}
                editable={!busy}
                autoCapitalize="none"
                autoCorrect={false}
                keyboardType={
                  field.type === 'number' ? 'decimal-pad' : field.type === 'url' ? 'url' : 'default'
                }
                secureTextEntry={field.type === 'secret'}
                autoComplete="off"
                importantForAutofill="no"
                value={read(field)}
                placeholder={field.placeholder}
                placeholderTextColor={c.muted}
                style={s.input}
                onChangeText={(value) => setValues((previous) => ({ ...previous, [field.id]: value }))}
              />
            )}
          </View>
        ))}
      {expanded &&
        item.options.map((option) => (
          <Button
            key={option.id}
            disabled={invalid || busy || snapshot.status !== 'online'}
            label={option.label}
            onPress={() =>
              confirm(option.label, option.confirm ?? item.title, () =>
                run(async () => {
                  const current = client.getSnapshot();
                  if (current.status !== 'online' || !current.settings.includes(item)) {
                    await client.refresh();
                    return;
                  }
                  const input = fields.length
                    ? Object.fromEntries(fields.map((field) => [field.id, read(field)]))
                    : undefined;
                  await client.configure(item, option.id, input);
                  close();
                }),
              )
            }
          />
        ))}
    </View>
  );
}

export function Disconnect({ client, busy, run }: Operations) {
  return (
    <Button
      label="Disconnect this phone"
      tone="danger"
      disabled={busy}
      onPress={() =>
        confirm('Disconnect this phone?', 'You will need a new invitation to connect again.', () =>
          run(() => client.disconnect()),
        )
      }
    />
  );
}
