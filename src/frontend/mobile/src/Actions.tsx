import React, { useEffect, useState } from 'react';
import {
  Alert,
  NativeModules,
  ScrollView,
  Switch,
  Pressable,
  StyleSheet,
  Text,
  TextInput,
  View,
} from 'react-native';
import type { Decision, Setting } from './client';
import type { Operations } from './Pairing';
import { Button, Icon, useDesign, themed } from './design';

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
  const { c, s } = useDesign();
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
  const { c, s } = useDesign();
  const ui = useStyles();
  const [expanded, setExpanded] = useState(false);
  const [values, setValues] = useState<Record<string, string>>({});
  const [section, setSection] = useState('Main');
  const agent = item.agent;
  const editing = !!agent || expanded;
  const fields = item.fields ?? [];
  const options = !agent
    ? item.options
    : item.options.filter((option) =>
        section === 'Connectors'
          ? option.id.startsWith('connector:') || (option.id === 'save' && dirty)
          : option.id === 'save' && ['Main', 'Persona', 'Runtime'].includes(section),
      );
  const dirty = fields.some(
    (field) => values[field.id] !== undefined && values[field.id] !== (field.value ?? ''),
  );
  const read = (field: (typeof fields)[number]) =>
    values[field.id] ?? (field.type === 'secret' ? '' : field.value ?? '');
  const invalid = fields.some((field) => field.required && !read(field).trim());
  function close() {
    setExpanded(false);
    setValues({});
  }
  return (
    <View style={s.card}>
      {!agent && item.options.length ? (
        <Pressable
          accessibilityRole="button"
          accessibilityState={{ expanded }}
          accessibilityLabel={expanded ? 'Close options' : 'Show options'}
          accessibilityHint={item.title}
          android_ripple={{ color: '#8295B22B' }}
          style={s.row}
          onPress={() => (expanded ? close() : setExpanded(true))}
        >
          <View style={s.fill}>
            <Text style={s.strong}>{item.title}</Text>
            {!!item.detail && <Text style={s.small}>{item.detail}</Text>}
          </View>
          <Icon name={expanded ? 'down' : 'next'} size={18} color={c.muted} />
        </Pressable>
      ) : (
        <>
          {!agent && <Text style={s.strong}>{item.title}</Text>}
          {!!item.detail && <Text style={s.small}>{item.detail}</Text>}
        </>
      )}
      {agent && (
        <>
          <ScrollView
            horizontal
            showsHorizontalScrollIndicator={false}
            keyboardShouldPersistTaps="handled"
            contentContainerStyle={ui.sections}
            accessibilityRole="tablist"
          >
            {['Main', 'Persona', 'Connectors', 'Skills', 'Runtime', 'Channels'].map((name) => (
              <Pressable
                key={name}
                accessibilityLabel={name}
                accessibilityRole="tab"
                accessibilityState={{ selected: section === name }}
                onPress={() => setSection(name)}
                style={[ui.section, section === name && ui.selected]}
              >
                <Text style={[s.strong, section === name && ui.selectedText]}>{name}</Text>
              </Pressable>
            ))}
          </ScrollView>
          {section === 'Persona' && !agent.persona && (
            <Text style={s.body}>Open Persona on your computer to set up a profile.</Text>
          )}
          {section === 'Runtime' && (
            <Text style={s.small}>
              Leave numbers blank to inherit defaults. A zero duration means no time limit. HITL expiry
              controls how long a request waits for human review.
            </Text>
          )}
          {section === 'Skills' && (
            <>
              <Text style={s.strong}>Attached skills</Text>
              {agent.skills.length ? (
                agent.skills.map((name, i) => (
                  <Text style={s.body} key={i}>
                    {name}
                  </Text>
                ))
              ) : (
                <Text style={s.body}>No skills attached.</Text>
              )}
              <Text style={s.small}>Manage skill attachments in the browser.</Text>
            </>
          )}
          {section === 'Channels' && (
            <Text style={s.body}>
              Open this agent in the browser and choose Channels to manage Telegram and Slack connections.
            </Text>
          )}
          {section === 'Connectors' && (
            <>
              <Text style={s.strong}>Allowed connectors</Text>
              <Text style={s.small}>
                Can edit includes deleting working files. Chat attachments remain read-only. Ask requires
                approval for that tool.
              </Text>
              <Text style={s.body}>{agent.connectors.join(', ') || 'No connectors allowed.'}</Text>
              {dirty && <Text style={s.small}>Save changes before adding or removing connectors.</Text>}
            </>
          )}
        </>
      )}
      {editing && !!item.connectorInfo && (
        <Text selectable style={s.body}>
          {item.connectorInfo}
        </Text>
      )}
      {editing &&
        fields
          .filter((field) => !agent || (field.section ?? 'Main') === section)
          .map((field) => (
            <View key={field.id}>
              <Text style={s.small}>
                {field.label}
                {field.required && ' *'}
              </Text>
              {field.choices ? (
                field.choices.length > 0 && (
                  <Pressable
                    accessibilityRole="button"
                    accessibilityLabel={field.label}
                    accessibilityValue={{
                      text: field.choices.find((choice) => choice.id === read(field))?.label,
                    }}
                    disabled={busy}
                    style={ui.choice}
                    onPress={async () => {
                      const choices = field.choices!;
                      const index = await NativeModules.Kautuka.choose(
                        field.label,
                        choices.map((choice) => choice.label),
                        choices.findIndex((choice) => choice.id === read(field)),
                      );
                      if (typeof index === 'number' && choices[index]) {
                        const value = choices[index]!.id;
                        setValues((previous) => ({ ...previous, [field.id]: value }));
                      }
                    }}
                  >
                    <Text style={[s.body, s.fill]}>
                      {field.choices.find((choice) => choice.id === read(field))?.label ?? 'Select'}
                    </Text>
                    <Icon name="down" color={c.muted} size={18} />
                  </Pressable>
                )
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
                  style={[s.input, field.id === 'prompt' && ui.instructions]}
                  onChangeText={(value) =>
                    setValues((previous) => ({
                      ...previous,
                      [field.id]: value,
                    }))
                  }
                />
              )}
            </View>
          ))}
      {editing &&
        options.map((option) =>
          option.id.startsWith('connector:') || option.id === 'toggle' ? (
            <View key={option.id} style={s.row}>
              <Text style={[s.body, s.fill]}>
                {agent ? option.label.replace(/^(Allow|Remove) /, '') : 'Enabled for my account'}
              </Text>
              <Switch
                accessibilityLabel={option.label}
                value={option.label.startsWith('Remove ') || option.label === 'Turn off'}
                disabled={busy || dirty || snapshot.status !== 'online'}
                trackColor={{ true: c.blue }}
                thumbColor={c.white}
                onValueChange={() =>
                  confirm(option.label, option.confirm, () => run(() => client.configure(item, option.id)))
                }
              />
            </View>
          ) : (
            <Button
              key={option.id}
              disabled={
                invalid ||
                busy ||
                snapshot.status !== 'online' ||
                (!!agent && (option.id === 'save' ? !dirty : dirty))
              }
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
                      ? Object.fromEntries(
                          fields
                            .filter((field) => !agent || values[field.id] !== undefined)
                            .map((field) => [field.id, read(field)]),
                        )
                      : undefined;
                    await client.configure(item, option.id, input);
                    close();
                  }),
                )
              }
            />
          ),
        )}
    </View>
  );
}

const useStyles = themed((c) =>
  StyleSheet.create({
    choice: {
      flexDirection: 'row',
      alignItems: 'center',
      minHeight: 48,
      borderBottomWidth: StyleSheet.hairlineWidth,
      borderColor: c.border,
    },
    sections: { gap: 12 },
    section: {
      paddingHorizontal: 4,
      minHeight: 48,
      justifyContent: 'center',
      borderBottomWidth: 3,
      borderColor: 'transparent',
    },
    selected: { borderColor: c.blue },
    selectedText: { color: c.blue },
    instructions: { minHeight: 128, textAlignVertical: 'top' },
  }),
);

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
