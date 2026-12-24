import React, { useEffect, useState } from 'react';
import { Alert, NativeModules, Switch, Pressable, StyleSheet, Text, TextInput, View } from 'react-native';
import { providerModels } from './editors';
import { request } from './gateway';
import { AgentActions } from './AgentActions';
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

function ChannelOptions({
  item,
  busy,
  onCommit,
}: {
  item: Setting;
  busy: boolean;
  onCommit: (id: string, values: Record<string, string>) => void;
}) {
  const { s, c } = useDesign();
  const [token, setToken] = useState('');
  const [editing, setEditing] = useState(false);
  const status = item.agent?.channels;
  if (!status) return <Text style={s.small}>Channel status unavailable. Refresh to try again.</Text>;
  return (
    <>
      <Text style={s.heading}>Telegram</Text>
      <Text style={s.body}>
        {status.separate ? 'Separate bot' : status.telegram ? 'Account bot' : 'No paired account'}
      </Text>
      <Text style={s.small}>
        {status.telegram
          ? 'A separate bot uses your existing Telegram conversation address.'
          : 'Pair your Telegram account before adding a separate bot.'}
      </Text>
      {status.telegram && !editing && (
        <Button
          label={status.separate ? 'Replace bot' : 'Set up separate bot'}
          tone="secondary"
          disabled={busy}
          onPress={() => setEditing(true)}
        />
      )}
      {editing && (
        <>
          <TextInput
            secureTextEntry
            autoCorrect={false}
            autoCapitalize="none"
            autoComplete="off"
            importantForAutofill="no"
            style={s.input}
            placeholderTextColor={c.muted}
            placeholder="Telegram bot token"
            accessibilityLabel="Telegram bot token"
            value={token}
            onChangeText={setToken}
          />
          <Button
            label="Save bot"
            disabled={busy || !token.trim()}
            onPress={() =>
              confirm('Save bot', 'Use a separate Telegram bot for ' + item.title + '?', () => {
                onCommit('bot', { botToken: token.trim() });
                setToken('');
                setEditing(false);
              })
            }
          />
          <Button
            label="Cancel"
            tone="secondary"
            onPress={() => {
              setToken('');
              setEditing(false);
            }}
          />
        </>
      )}
      {status.separate && !editing && (
        <Button
          label="Use account bot"
          tone="danger"
          disabled={busy}
          onPress={() =>
            confirm('Use account bot', 'Disconnect the separate bot for ' + item.title + '?', () =>
              onCommit('resetBot', {}),
            )
          }
        />
      )}
      <Text style={s.heading}>Slack</Text>
      <Text style={s.body}>{status.slack ? 'Account bot configured' : 'No active account bot'}</Text>
      <Text style={s.small}>
        Slack uses your account connection. Check the conversation header for where replies are sent.
      </Text>
    </>
  );
}

export function Preference({
  item,
  client,
  snapshot,
  busy,
  run,
  afterSave,
}: Operations & { item: Setting; afterSave?: (action: string) => void }) {
  const { c, s } = useDesign();
  const ui = useStyles();
  const [expanded, setExpanded] = useState(false);
  const [values, setValues] = useState<Record<string, string>>({});
  const [section, setSection] = useState('Main');
  const agent = item.agent;
  const editing = !!agent || expanded;
  const baseFields = item.fields ?? [];
  const reasoning = baseFields.find((f) => f.reasoning)?.reasoning;
  const modelId = reasoning?.models && (values.model ?? baseFields.find((f) => f.id === 'model')?.value);
  const providerId = reasoning?.providerId ?? values.provider;
  const modelName = values.modelName ?? values.name ?? baseFields.find((f) => f.id === 'modelName')?.value;
  const catalogProvider = editing && reasoning && !reasoning.models ? providerId : undefined;
  const [catalog, setCatalog] = useState<{
    provider: string;
    choices: { id: string; label: string }[];
  }>();
  useEffect(() => {
    setCatalog(undefined);
    if (!catalogProvider) return;
    let active = true;
    void providerModels(catalogProvider)
      .catch(() => [])
      .then((choices) => {
        if (active) setCatalog({ provider: catalogProvider, choices });
      });
    return () => {
      active = false;
    };
  }, [catalogProvider]);
  const tags = catalog?.provider === catalogProvider ? catalog?.choices : undefined;
  const lookup =
    editing && reasoning && section === 'Main' && (modelId || (providerId && modelName?.trim()))
      ? JSON.stringify(modelId ? { modelId } : { providerId, modelName })
      : '';
  const [control, setControl] = useState<{
    key: string;
    levels: string[];
    default: string | null;
  }>();
  React.useEffect(() => {
    if (!lookup) return;
    let active = true;
    const timer = setTimeout(() => {
      void request<{ levels: string[]; default: string | null }>(
        '/api/settings/models/reasoning',
        JSON.parse(lookup)
      )
        .then((data) => {
          if (active && Array.isArray(data?.levels)) setControl({ ...data, key: lookup });
        })
        .catch(() => {
          if (active) setControl(undefined);
        });
    }, 300);
    return () => {
      active = false;
      clearTimeout(timer);
    };
  }, [lookup]);
  const discovered = control?.key === lookup ? control : undefined;
  const inherited = (modelId && reasoning?.models?.[modelId]) || discovered?.default;
  const display = (level: string) => (level === 'xhigh' ? 'Extra high' : level.charAt(0).toUpperCase() + level.slice(1));
  const fields = baseFields.flatMap((field) => {
    if (!field.reasoning) return [field];
    const selected = values.reasoning ?? field.value;
    if (!discovered?.levels.length && !selected) return [];
    const fallback =
      (modelId ? 'Inherit from model' : 'Provider default') +
      (inherited ? ' (' + display(inherited) + ')' : '');
    const levels = discovered?.levels ?? [];
    return [
      {
        ...field,
        choices: [
          { id: '', label: fallback },
          ...levels.map((id) => ({ id, label: display(id) })),
          ...(selected && !levels.includes(selected)
            ? [{ id: selected, label: display(selected) + ' (saved)' }]
            : []),
        ],
      },
    ];
  });
  const [access, setAccess] = useState(false);
  const [panel, setPanel] = useState('');
  const [query, setQuery] = useState('');
  const bound = fields.filter((f) => f.connector && f.id === JSON.stringify([f.connector]));
  const skills = fields.filter((f) => f.skill);
  const sandbox = (values.sandbox ?? fields.find((f) => f.id === 'sandbox')?.value) === 'yes';
  async function choose(field: (typeof fields)[number]) {
    const choices = field.choices!;
    const index = await NativeModules.Kautuka.choose(
      field.label,
      choices.map((choice) => choice.label),
      choices.findIndex((choice) => choice.id === read(field)),
    );
    if (typeof index === 'number' && choices[index]) {
      const value = choices[index]!.id;
      setValues((previous) => ({
        ...previous,
        ...(field.id.startsWith('context:') && value === 'AgentContext'
          ? { ['skillFiles:' + field.id.slice(8)]: 'OwnContext' }
          : {}),
        ...(field.id === 'auth' ? { token: '' } : {}),
        ...(reasoning && (field.id === 'provider' || field.id === 'model') && value !== read(field)
          ? { reasoning: '', ...(field.id === 'provider' ? { name: '' } : {}) }
          : {}),
        ...(catalogProvider && (field.id === 'name' || field.id === 'modelName') && value !== read(field)
          ? { reasoning: '' }
          : {}),
        [field.id]: value,
      }));
    }
  }
  const dirty = fields.some(
    (field) => values[field.id] !== undefined && values[field.id] !== (field.value ?? ''),
  );
  const options = !agent
    ? item.options
    : item.options.filter((option) =>
        section === 'Connectors'
          ? option.id.startsWith('connector:') || (option.id === 'save' && dirty)
          : option.id === 'save' &&
            (['Main', 'Persona', 'Runtime'].includes(section) || (section === 'Skills' && dirty)),
      );
  const read = (field: (typeof fields)[number]) =>
    values[field.id] ?? (field.type === 'secret' ? '' : field.value ?? '');
  const tools = fields.filter((field) => field.agentTool);
  const exposed = (values.exposure ?? fields.find((field) => field.id === 'exposure')?.value) === 'yes';
  const conflict = exposed && tools.some((field) => read(field) !== 'off');
  const summary = fields
    .filter((f) => f.agentTool || f.section === 'Skills' || f.id === 'sandbox')
    .filter((field) => read(field) !== field.value)
    .map((field) => field.label + ' · ' + field.choices?.find((choice) => choice.id === read(field))?.label);
  if (values.exposure && values.exposure !== fields.find((f) => f.id === 'exposure')?.value)
    summary.push(exposed ? 'Expose as tool' : 'Stop exposing as tool');
  const invalid =
    conflict ||
    fields.some(
      (field) => field.required && !read(field).trim() && (!agent || values[field.id] !== undefined),
    );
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
          (item.group === 'Channels' && option.id !== 'save' && dirty) ||
          busy ||
          snapshot.status !== 'online' ||
          (!!agent && (option.id === 'save' ? !dirty : dirty))
        }
        tone={
          ['remove', 'suspend'].includes(option.id)
            ? 'danger'
            : ['test', 'pair'].includes(option.id)
            ? 'secondary'
            : 'primary'
        }
        label={option.label}
        onPress={() =>
          confirm(
            option.label,
            [option.confirm ?? item.title, ...(option.id === 'save' ? summary : [])].join('\n'),
            () =>
              run(async () => {
                const current = client.getSnapshot();
                if (current.status !== 'online' || (!afterSave && !current.settings.includes(item))) {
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
                afterSave?.(option.id);
              }),
          )
        }
      />
    );
  }
  function close() {
    setExpanded(false);
    setPanel('');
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
            {!!item.detail && (
              <Text numberOfLines={expanded ? undefined : 2} style={s.small}>
                {item.detail}
              </Text>
            )}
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
                onPress={() => {
                  setSection(name);
                  setPanel('');
                  setQuery('');
                }}
                style={[ui.section, section === name && ui.selected]}
              >
                <Text style={[ui.sectionText, section === name && ui.selectedText]}>{name}</Text>
              </Pressable>
            ))}
          </View>
          {section === 'Persona' && (
            <View style={s.row}>
              <AgentAvatar agent={{ icon: values.icon ?? agent.icon, color: values.color ?? agent.color }} />
              <Text style={[s.strong, s.fill]}>{values.name || item.title}</Text>
            </View>
          )}
          {section === 'Skills' && (
            <>
              <Text style={s.heading}>Skills</Text>
              {query.trim() !== '' &&
                !skills.some((f) => f.label.toLowerCase().includes(query.trim().toLowerCase())) && (
                  <Text style={s.small}>No matching skills.</Text>
                )}
              {!agent.catalogAvailable && (
                <Text style={s.small}>Skill library unavailable. Refresh to try again.</Text>
              )}
              {!sandbox && <Text style={s.small}>Turn on the agent sandbox in Runtime to use skills.</Text>}
              {!skills.length && (
                <Text style={s.body}>{agent.skills.join(', ') || 'No skills available.'}</Text>
              )}
              {skills.length > 4 && (
                <TextInput
                  style={s.input}
                  value={query}
                  accessibilityLabel="Search skills"
                  onChangeText={setQuery}
                  placeholder="Search skills"
                  placeholderTextColor={c.muted}
                />
              )}
              {skills
                .filter((f) => f.label.toLowerCase().includes(query.trim().toLowerCase()))
                .map((f) => {
                  const skill = f.skill!;
                  const mode = read(f);
                  const context = fields.find((other) => other.id === 'context:' + f.id.slice(6))!;
                  const access = fields.find((other) => other.id === 'skillFiles:' + f.id.slice(6));
                  return (
                    <View key={f.id} style={ui.agentTool}>
                      <Pressable
                        accessibilityRole="button"
                        accessibilityLabel={f.label}
                        accessibilityState={{ expanded: panel === f.id }}
                        onPress={() => setPanel(panel === f.id ? '' : f.id)}
                        style={[s.row, ui.disclosure]}
                      >
                        <View style={s.fill}>
                          <Text style={s.strong}>{f.label}</Text>
                          <Text style={s.small}>
                            {f.choices?.find((c1) => c1.id === mode)?.label ?? 'Unavailable'}
                          </Text>
                        </View>
                        <Icon name={panel === f.id ? 'down' : 'next'} color={c.muted} />
                      </Pressable>
                      {panel === f.id && (
                        <>
                          <Text style={s.small}>
                            {skill.available
                              ? skill.description
                              : 'Unavailable. Existing access can be disabled.'}
                          </Text>
                          <View style={ui.sections}>
                            {f.choices?.map((opt) => {
                              const disabled =
                                busy || snapshot.status !== 'online' || (!sandbox && opt.id !== 'disabled');
                              return (
                                <Pressable
                                  key={opt.id}
                                  accessibilityRole="radio"
                                  accessibilityState={{ checked: opt.id === mode, disabled }}
                                  accessibilityLabel={f.label + ' · ' + opt.label}
                                  disabled={disabled}
                                  onPress={() => setValues((prev) => ({ ...prev, [f.id]: opt.id }))}
                                  style={[ui.section, opt.id === mode && ui.selected, disabled && s.disabled]}
                                >
                                  <Text style={[ui.sectionText, opt.id === mode && ui.selectedText]}>
                                    {opt.label}
                                  </Text>
                                </Pressable>
                              );
                            })}
                          </View>
                          {mode !== 'disabled' && skill.available && (
                            <>
                              <Text style={s.small}>Where it runs</Text>
                              <Pressable accessibilityRole="button" accessibilityLabel={context.label}
                                disabled={busy || !sandbox} onPress={() => choose(context)} style={ui.choice}>
                                <Text style={[s.body, s.fill]}>
                                  {context.choices?.find((opt) => opt.id === read(context))?.label}
                                </Text>
                                <Icon name="down" />
                              </Pressable>
                              {read(context) === 'AgentContext' ? (
                                <Text style={s.small}>Shares the agent sandbox. Can change or delete files, including chat attachments.</Text>
                              ) : access && (
                                <>
                                  <Text style={s.small}>Agent Files</Text>
                                  <Pressable accessibilityRole="button" accessibilityLabel={access.label}
                                    disabled={busy || !sandbox} onPress={() => choose(access)} style={ui.choice}>
                                    <Text style={[s.body, s.fill]}>
                                      {access.choices?.find((opt) => opt.id === read(access))?.label}
                                    </Text>
                                    <Icon name="down" />
                                  </Pressable>
                                  {read(access) === 'OwnContextWithEditableAgentFiles' && (
                                    <Text style={s.small}>Can change or delete working files across this agent’s chats. Chat attachments stay read-only.</Text>
                                  )}
                                </>
                              )}
                            </>
                          )}
                        </>
                      )}
                    </View>
                  );
                })}
            </>
          )}
          {section === 'Channels' && (
            <ChannelOptions
              key={item.id}
              item={item}
              busy={busy || dirty || snapshot.status !== 'online'}
              onCommit={(id, input) => run(() => client.configure(item, id, input))}
            />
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
              <Text style={s.heading}>Connector permissions</Text>
              {!bound.length && (
                <Text style={s.small}>{agent.connectors.join(', ') || 'No connectors allowed.'}</Text>
              )}
              {bound.map((field) => {
                const id = field.connector!;
                const label = field.label.replace(/ · Agent Files$/, '');
                const count = fields.filter((f) => f.connector === id && f.choices?.length).length - 1;
                return (
                  <Pressable
                    key={id}
                    accessibilityLabel={'Permissions for ' + label}
                    accessibilityRole="button"
                    accessibilityState={{ expanded: panel === id }}
                    style={[s.row, ui.disclosure]}
                    onPress={() => {
                      setPanel(panel === id ? '' : id);
                      setQuery('');
                    }}
                  >
                    <View style={s.fill}>
                      <Text style={s.strong}>{label}</Text>
                      {field.remoteConnector && <Text style={s.small}>Remote connector · No mounted files</Text>}
                    </View>
                    <Text style={s.small}>
                      {count > 0 ? count + (count === 1 ? ' tool' : ' tools') : 'Files'}
                    </Text>
                    <Icon name={panel === id ? 'down' : 'next'} color={c.muted} />
                  </Pressable>
                );
              })}
              {bound.some((field) => field.connector === panel && !field.remoteConnector) && (
                <Text style={s.small}>
                  Access applies across this agent’s chats. Can edit allows changing or deleting working files. Chat attachments stay read-only.
                </Text>
              )}
              {panel && fields.filter((f) => f.connector === panel).length > 6 ? (
                <TextInput
                  style={s.input}
                  accessibilityLabel="Find a tool"
                  placeholder="Find a tool"
                  placeholderTextColor={c.muted}
                  value={query}
                  onChangeText={setQuery}
                />
              ) : null}
              {dirty && <Text style={s.small}>Save changes before adding or removing connectors.</Text>}
              {fields.some((f) => !f.connector && f.id.startsWith('["@built-in",')) && (
                <>
                  <Text style={s.heading}>Built-in tools</Text>
                  <Text style={s.small}>Chat links follow edits. Linked channels receive the file when sent.</Text>
                </>
              )}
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
            (f) =>
              !(item.id === 'new-connector' && f.id === 'token' && (values.auth ?? 'none') === 'none') &&
              !(item.group === 'Workflows' && ['frequency', 'time'].includes(f.id) && panel !== 'schedule'),
          )
          .filter(
            (field) =>
              !agent ||
              (!field.agentTool && !field.remoteConnector &&
                field.section !== 'Skills' &&
                (field.section !== 'Runtime' ||
                  ['sandbox', 'history', 'summaries', 'memory'].includes(field.id) ||
                  panel === 'limits') &&
                (!field.connector ||
                  (field.connector === panel &&
                    field.label.toLowerCase().includes(query.trim().toLowerCase()))) &&
                (field.id !== 'toolDescription' || exposed) &&
                (field.section ?? 'Main') === section),
          )
          .map((field) => (
            <View key={field.id}>
              {field.id === 'icon' && (
                <View style={[s.row, ui.icons]}>
                  {['🤖', '🔍', '💻', '📊', '🛡️', '✨', '🧭', '📝'].map((icon) => (
                    <Pressable
                      key={icon}
                      style={[ui.emoji, read(field) === icon && ui.picked]}
                      onPress={() => setValues((prev) => ({ ...prev, icon }))}
                      accessibilityRole="button"
                      accessibilityLabel={'Use ' + icon}
                      accessibilityState={{ selected: read(field) === icon }}
                    >
                      <Text style={s.heading}>{icon}</Text>
                    </Pressable>
                  ))}
                </View>
              )}
              {field.id === 'exposure' && (
                <Text style={s.small}>
                  Other agents need permission to call this agent. An exposed agent cannot call other agents.
                </Text>
              )}
              {field.id === 'history' && <Text style={ui.subheading}>Conversation memory</Text>}
              {field.id === 'sandbox' && (
                <Text style={s.small}>Skills need a sandbox. Changing this affects where tools can run.</Text>
              )}
              {field.id === 'maxRunDurationSeconds' && (
                <>
                  <Text style={ui.subheading}>Time limits</Text>
                  <Text style={s.small}>Leave blank for defaults. Enter 0 seconds for no time limit.</Text>
                </>
              )}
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
              {catalogProvider && (field.id === 'name' || field.id === 'modelName') && (
                tags?.length ? (
                  <Pressable
                    accessibilityRole="button"
                    disabled={busy}
                    style={ui.choice}
                    accessibilityLabel="Choose from provider"
                    onPress={() => choose({ ...field, choices: tags })}
                  >
                    <Text style={[s.body, s.fill]}>Choose from provider</Text>
                    <Icon name="down" color={c.muted} size={18} />
                  </Pressable>
                ) : (
                  <Text style={{ color: c.muted }}>
                    {tags ? 'No list available. Enter the ID manually.' : 'Looking up models…'}
                  </Text>
                )
              )}
              {field.id === 'color' && field.choices ? (
                <View style={[s.row, ui.icons]}>
                  {field.choices.map((choice) => (
                    <Pressable
                      key={choice.id}
                      disabled={busy}
                      accessibilityRole="radio"
                      accessibilityLabel={choice.label}
                      accessibilityState={{ checked: read(field) === choice.id }}
                      style={ui.swatch}
                      onPress={() => setValues((prev) => ({ ...prev, color: choice.id }))}
                    >
                      <View style={[ui.dot, { backgroundColor: choice.id }]}>
                        {read(field) === choice.id && <Icon name="check" color={c.white} size={18} />}
                      </View>
                    </Pressable>
                  ))}
                </View>
              ) : field.choices ? (
                field.choices.length > 0 && (
                  <Pressable
                    accessibilityRole="button"
                    accessibilityLabel={field.label}
                    accessibilityValue={{
                      text: field.choices.find((choice) => choice.id === read(field))?.label,
                    }}
                    disabled={busy}
                    style={ui.choice}
                    onPress={() => choose(field)}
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
                  maxLength={field.id === 'toolDescription' ? 200 : field.id === 'icon' ? 16 : undefined}
                  multiline={['prompt', 'toolDescription', 'content', 'task', 'instructions'].includes(
                    field.id,
                  )}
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
                      ...(reasoning && !reasoning.models && (field.id === 'name' || field.id === 'modelName')
                        ? { reasoning: '' }
                        : {}),
                      [field.id]: value,
                    }))
                  }
                />
              )}
            </View>
          ))}
      {section === 'Runtime' && (
        <>
          <Pressable
            accessibilityRole="button"
            accessibilityLabel="Advanced limits"
            accessibilityState={{ expanded: panel === 'limits' }}
            style={[s.row, ui.disclosure]}
            onPress={() => setPanel(panel === 'limits' ? '' : 'limits')}
          >
            <Text style={[s.strong, s.fill]}>
              {panel === 'limits' ? 'Hide advanced limits' : 'Advanced limits'}
            </Text>
            <Icon name={panel === 'limits' ? 'down' : 'next'} />
          </Pressable>
        </>
      )}
      {agent && section === 'Connectors' && options.some((option) => option.id.startsWith('connector:')) && (
        <Pressable
          accessibilityRole="button"
          accessibilityLabel="Manage connectors"
          accessibilityState={{ expanded: access }}
          onPress={() => {
            setAccess(!access);
            setPanel('');
            setQuery('');
          }}
          style={[s.row, ui.disclosure]}
        >
          <Text style={[s.strong, s.fill]}>Manage connectors</Text>
          <Icon name={access ? 'down' : 'next'} />
        </Pressable>
      )}
      {editing && item.group === 'Workflows' && options.some((o) => o.id === 'schedule') && (
        <Pressable
          accessibilityLabel="Schedule"
          accessibilityRole="button"
          accessibilityState={{ expanded: panel === 'schedule' }}
          style={[s.row, ui.disclosure]}
          onPress={() => setPanel(panel === 'schedule' ? '' : 'schedule')}
        >
          <Text style={[s.strong, s.fill]}>{panel === 'schedule' ? 'Cancel scheduling' : 'Schedule'}</Text>
          <Icon name={panel === 'schedule' ? 'down' : 'next'} />
        </Pressable>
      )}
      {editing && dirty && item.group === 'Channels' && options.length > 1 && (
        <Text style={s.small}>Save or close your edits before using other actions.</Text>
      )}
      {editing &&
        options
          .filter((o) =>
            o.id === 'schedule' ? panel === 'schedule' : o.id !== 'run' || panel !== 'schedule',
          )
          .filter((option) => !option.id.startsWith('connector:') || access)
          .map((option) =>
            option.id.startsWith('connector:') || (option.id === 'toggle' && item.group === 'Connectors') ? (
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
      {agent && section === 'Main' && snapshot.status === 'online' && (
        <AgentActions
          key={item.id + ':' + agent.revision}
          client={client}
          item={item}
          dirty={dirty}
          busy={busy}
          run={run}
        />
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
    swatch: { minHeight: 48, minWidth: 48, flexGrow: 1, alignItems: 'center', justifyContent: 'center' },
    dot: { height: 27, width: 27, borderRadius: 14, alignItems: 'center', justifyContent: 'center' },
    icons: { flexWrap: 'wrap', gap: 0 },
    emoji: {
      flexBasis: '25%',
      minWidth: 48,
      minHeight: 48,
      borderRadius: 24,
      alignItems: 'center',
      justifyContent: 'center',
    },
    picked: { backgroundColor: c.pale },
    disclosure: { minHeight: 48 },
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
