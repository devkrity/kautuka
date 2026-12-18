import React, { useEffect, useState } from 'react';
import { Alert, NativeModules, Switch, Pressable, StyleSheet, Text, TextInput, View } from 'react-native';
import { AgentAvatar } from './ChatRow';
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
  approval: 'Tool request',
  network: 'Network access',
  workflow: 'Review',
  device: 'Phone pairing',
};

// Only split simple, losslessly round-trippable text inputs. Never collapse
// duplicate keys, silently round large integers or shorten a command for approval.
function requestFields(detail: string): [string, string][] | undefined {
  if (detail.length > 8192 || !detail.startsWith('{')) return;
  try {
    const value = JSON.parse(detail);
    if (JSON.stringify(value) !== detail) return;
    const pairs = Object.entries(value);
    if (
      !pairs.length ||
      pairs.length > 12 ||
      pairs.some(
        ([key, v]) =>
          !/^[a-zA-Z][a-zA-Z0-9_]{0,47}$/.test(key) ||
          typeof v !== 'string' ||
          !v ||
          v.trim() !== v ||
          /[\u202a-\u202e\u2066-\u2069]/.test(v),
      )
    )
      return;
    return pairs as [string, string][];
  } catch {
    return;
  }
}

function RequestDetail({ detail }: { detail: string }) {
  const { s } = useDesign();
  const ui = useStyles();
  const [raw, setRaw] = useState(false);
  const fields = React.useMemo(() => requestFields(detail), [detail]);
  const toggle = raw ? 'Show fields' : 'Show original';
  return (
    <View>
      {fields && !raw ? (
        <View style={ui.fieldList}>
          {fields.map(([key, value]) => (
            <View key={key} style={ui.pair}>
              <Text style={[s.small, ui.fieldName]}>{key}</Text>
              <Text selectable style={[s.body, s.fill]}>
                {value}
              </Text>
            </View>
          ))}
        </View>
      ) : (
        <Text selectable style={[s.body, /^\s*(?:\[|\{)/.test(detail) && ui.parameters]}>
          {detail}
        </Text>
      )}
      {fields && (
        <Pressable
          style={ui.original}
          accessibilityRole="button"
          accessibilityLabel={toggle}
          onPress={() => setRaw(!raw)}
        >
          <Text style={ui.link}>{toggle}</Text>
          <Icon name={raw ? 'down' : 'next'} size={15} />
        </Pressable>
      )}
    </View>
  );
}

export function Review({ item, client, snapshot, busy, run }: Operations & { item: Decision }) {
  const { c, s } = useDesign();
  const ui = useStyles();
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
      <Text accessibilityRole="header" style={ui.requestTitle}>
        {item.title}
      </Text>
      <RequestDetail detail={item.detail} />
      {expired ? (
        <Text style={s.small}>This request is no longer available.</Text>
      ) : (
        <>
          {!!expires && <Text style={s.small}>Expires {new Date(expires).toLocaleString()}</Text>}
          {item.actions.some((action) => action.reasonRequired) && (
            <TextInput
              placeholder={'Reason to ' + item.actions.find((a) => a.reasonRequired)?.label.toLowerCase()}
              placeholderTextColor={c.muted}
              accessibilityLabel="Reason"
              multiline
              style={s.input}
              value={reason}
              onChangeText={setReason}
            />
          )}
          <View style={ui.actions}>
            {item.actions.map((action) => (
              <View style={ui.action} key={action.id}>
                <Button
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
              </View>
            ))}
          </View>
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
  const dirty = fields.some(
    (field) => values[field.id] !== undefined && values[field.id] !== (field.value ?? ''),
  );
  const options = !agent
    ? item.options
    : item.options.filter((option) =>
        section === 'Connectors'
          ? option.id.startsWith('connector:') || (option.id === 'save' && dirty)
          : option.id === 'save' && ['Main', 'Persona', 'Runtime'].includes(section),
      );
  const read = (field: (typeof fields)[number]) =>
    values[field.id] ?? (field.type === 'secret' ? '' : field.value ?? '');
  const tools = fields.filter((field) => field.agentTool);
  const exposed = (values.exposure ?? fields.find((field) => field.id === 'exposure')?.value) === 'yes';
  const conflict = exposed && tools.some((field) => read(field) !== 'off');
  const summary = tools
    .filter((field) => read(field) !== field.value)
    .map((field) => field.label + ' · ' + field.choices?.find((choice) => choice.id === read(field))?.label);
  if (values.exposure && values.exposure !== fields.find((f) => f.id === 'exposure')?.value)
    summary.push(exposed ? 'Expose as tool' : 'Stop exposing as tool');
  const invalid = conflict || fields.some((field) => field.required && !read(field).trim());
  const toolSave =
    section === 'Connectors' && tools.some((field) => read(field) !== field.value)
      ? options.find((option) => option.id === 'save')
      : undefined;
  function actionButton(option: Setting['options'][number]) {
    return (
      <Button
        key={option.id}
        disabled={
          invalid ||
          busy ||
          snapshot.status !== 'online' ||
          (!!agent && (option.id === 'save' ? !dirty : dirty))
        }
        tone={option.id === 'remove' ? 'danger' : 'primary'}
        label={option.label}
        onPress={() =>
          confirm(
            option.label,
            [option.confirm ?? item.title, ...(option.id === 'save' ? summary : [])].join('\n'),
            () =>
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
    );
  }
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
          <View style={ui.sections} accessibilityRole="tablist">
            {['Main', 'Persona', 'Connectors', 'Skills', 'Runtime', 'Channels'].map((name) => (
              <Pressable
                key={name}
                accessibilityLabel={name}
                accessibilityRole="tab"
                accessibilityState={{ selected: section === name }}
                onPress={() => setSection(name)}
                style={[ui.section, section === name && ui.selected]}
              >
                <Text style={[ui.sectionText, section === name && ui.selectedText]}>{name}</Text>
              </Pressable>
            ))}
          </View>
          {section === 'Persona' && !agent.persona && (
            <Text style={s.body}>Open Persona on your computer to set up a profile.</Text>
          )}
          {section === 'Runtime' && (
            <Text style={s.small}>
              Leave a field blank to use Kautuka’s default. Enter 0 seconds for no time limit.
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
              <Text style={s.heading}>Agent Tools</Text>
              <Text style={s.small}>
                {exposed
                  ? 'This agent is exposed as a tool. Turn off “Expose as tool” in Main before allowing it to call other agents.'
                  : tools.length
                  ? 'Choose when ' + item.title + ' can call another agent.'
                  : 'No other agents are exposed as tools. Open another agent’s Main settings to expose it.'}
              </Text>
              {tools.map((field) => {
                const target = field.agentTool!;
                const mode = read(field);
                return (
                  <View key={field.id} style={ui.agentTool}>
                    <View style={s.row}>
                      <AgentAvatar agent={target} size={32} />
                      <View style={s.fill}>
                        <Text style={s.strong}>{field.label}</Text>
                        {!!target.description && <Text style={s.small}>{target.description}</Text>}
                      </View>
                    </View>
                    <View accessibilityRole="radiogroup" accessibilityLabel={field.label} style={ui.sections}>
                      {field.choices?.map((choice) => {
                        const selected = choice.id === mode;
                        const disabled =
                          busy ||
                          snapshot.status !== 'online' ||
                          (choice.id !== 'off' && (exposed || target.unavailable));
                        return (
                          <Pressable
                            key={choice.id}
                            disabled={disabled}
                            accessibilityRole="radio"
                            accessibilityLabel={field.label + ' · ' + choice.label}
                            accessibilityState={{ checked: selected, disabled }}
                            style={[ui.section, selected && ui.selected, disabled && !selected && s.disabled]}
                            onPress={() => setValues((previous) => ({ ...previous, [field.id]: choice.id }))}
                          >
                            <Text style={[ui.sectionText, selected && ui.selectedText]}>{choice.label}</Text>
                          </Pressable>
                        );
                      })}
                    </View>
                    <Text style={s.small}>
                      {target.unavailable
                        ? 'Unavailable. You can remove existing access.'
                        : mode === 'ask'
                        ? 'Requires your approval before each call.'
                        : mode === 'on'
                        ? item.title + ' can call ' + field.label + ' without asking you first.'
                        : 'Cannot be called by ' + item.title + '.'}
                    </Text>
                  </View>
                );
              })}
              {toolSave && actionButton(toolSave)}
              <Text style={s.strong}>Allowed connectors</Text>
              <Text style={s.small}>
                “Can edit” also allows deleting working files. Chat attachments are always read-only.
              </Text>
              <Text style={s.body}>{agent.connectors.join(', ') || 'No connectors allowed.'}</Text>
              {dirty && <Text style={s.small}>Save changes before adding or removing connectors.</Text>}
            </>
          )}
        </>
      )}
      {conflict && (
        <Text accessibilityRole="alert" style={s.strong}>
          Disable all agent tools in Connectors or turn off “Expose as tool” in Main before saving.
        </Text>
      )}
      {editing && !!item.connectorInfo && (
        <Text selectable style={s.body}>
          {item.connectorInfo}
        </Text>
      )}
      {editing &&
        fields
          .filter(
            (field) =>
              !agent ||
              (!field.agentTool &&
                (field.id !== 'toolDescription' || exposed) &&
                (field.section ?? 'Main') === section),
          )
          .map((field) => (
            <View key={field.id}>
              {field.id === 'exposure' && (
                <Text style={s.small}>
                  Other agents need permission to call this agent. An exposed agent cannot call other agents.
                </Text>
              )}
              {field.id === 'maxRunDurationSeconds' && <Text style={ui.subheading}>Time limits</Text>}
              {field.id === 'maxParallelTools' && (
                <>
                  <Text style={ui.subheading}>Tool use</Text>
                  <Text style={s.small}>Running tools together requires multiple tools in one step.</Text>
                </>
              )}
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
                  maxLength={field.id === 'toolDescription' ? 200 : undefined}
                  multiline={field.id === 'prompt' || field.id === 'toolDescription'}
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
      {agent && section === 'Connectors' && options.some((option) => option.id.startsWith('connector:')) && (
        <Text style={ui.subheading}>Access for {item.title}</Text>
      )}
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
          ) : option === toolSave ? null : (
            actionButton(option)
          ),
        )}
    </View>
  );
}

const useStyles = themed((c) =>
  StyleSheet.create({
    subheading: { fontSize: 15, fontWeight: '500', color: c.ink, marginVertical: 5 },
    fieldList: { gap: 6 },
    pair: { flexDirection: 'row', alignItems: 'baseline', gap: 12 },
    fieldName: { width: '28%' },
    original: { flexDirection: 'row', alignItems: 'center', gap: 3, minHeight: 48 },
    link: { color: c.blue, fontSize: 13, fontWeight: '500' },
    parameters: {
      fontFamily: 'monospace',
      fontSize: 13,
      lineHeight: 20,
      padding: 12,
      backgroundColor: c.wash,
      borderRadius: 12,
    },
    agentTool: {
      gap: 8,
      paddingVertical: 10,
      borderBottomWidth: StyleSheet.hairlineWidth,
      borderColor: c.border,
    },
    choice: {
      flexDirection: 'row',
      alignItems: 'center',
      minHeight: 48,
      borderBottomWidth: StyleSheet.hairlineWidth,
      borderColor: c.border,
    },
    requestTitle: { fontSize: 16, fontWeight: '500', color: c.ink, letterSpacing: -0.15 },
    actions: { flexDirection: 'row', flexWrap: 'wrap', gap: 8 },
    action: { flexGrow: 1, flexBasis: 132 },
    sections: { flexDirection: 'row', flexWrap: 'wrap', gap: 4 },
    section: {
      flexBasis: '31%',
      flexGrow: 1,
      minHeight: 48,
      backgroundColor: c.wash,
      borderRadius: 14,
      alignItems: 'center',
      justifyContent: 'center',
      paddingVertical: 6,
    },
    selected: { backgroundColor: c.blue },
    sectionText: { color: c.muted, fontWeight: '500', fontSize: 13, textAlign: 'center' },
    selectedText: { color: c.onPrimary },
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
