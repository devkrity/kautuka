import { Alert } from 'react-native';
import { agentIdentity } from './client';
import type { Setting, SettingField } from './client';
import { ApiError, enc, native, request, type Account, type Agent, type Device } from './gateway';

type Provider = { id: string; type: string; settings: Record<string, unknown> };
type ProviderType = {
  type: string;
  friendlyName: string;
  requiresApiKey: boolean;
  requiresBaseUrl: boolean;
  defaultBaseUrl?: string;
};
type Model = {
  id: string;
  modelName: string;
  providerId: string;
  settings: Record<string, unknown>;
};
type Connector = {
  id: string;
  name: string;
  enabled: boolean;
  scope: string;
  toolCount?: number | null;
  toolNames?: string[];
  description?: string;
  isInternalSystemConnector?: boolean;
  transport: string;
};
export type Editor = {
  item: Setting;
  save: (option: string, fields: Record<string, string>) => Promise<void>;
};
export class InputError extends Error {}

async function providerSave(body: Provider) {
  const route = '/api/settings/providers/save';
  const response = await native.request('POST', route, JSON.stringify(body));
  if (response.status >= 200 && response.status < 300) return;
  if (response.status !== 409) throw new ApiError(response.status);
  const { destination, port, allowLan, revision } = JSON.parse(response.body);
  if (
    typeof destination !== 'string' ||
    typeof port !== 'number' ||
    typeof allowLan !== 'boolean' ||
    typeof revision !== 'string'
  )
    throw new ApiError(409);
  const consent = await new Promise<boolean>((resolve) =>
    Alert.alert(
      'Allow network access for everyone?',
      destination +
        ':' +
        port +
        '\n' +
        (allowLan ? 'This includes local network access.' : 'Local network access is excluded.'),
      [
        { text: 'Cancel', style: 'cancel', onPress: () => resolve(false) },
        { text: 'Allow and save', onPress: () => resolve(true) },
      ],
      { cancelable: true, onDismiss: () => resolve(false) },
    ),
  );
  if (!consent) throw new InputError('Provider settings were not saved.');
  await request(route, {
    ...body,
    networkPermission: { destination, port, allowLan, revision },
  });
}

async function addConnector(_: string, fields: Record<string, string>) {
  const httpUrl = fields.url?.trim();
  const secret = fields.token?.trim();
  if (!httpUrl || !/^https:\/\/[^/?#@\s]+(?:\/[^?#\s]*)?$/i.test(httpUrl))
    throw new InputError('Use an HTTPS address without embedded keys, user details or query parameters.');
  const connectorId = 'mobile-' + (await native.requestId());
  const candidate = {
    name: fields.name?.trim(),
    scope: 'user',
    transport: 'http',
    httpUrl,
    enabled: true,
    envKeys: [],
    credentials: secret ? [{ key: 'token', label: 'Bearer token', required: true }] : [],
    httpHeaders: secret ? [{ name: 'Authorization', credentialKey: 'token', prefix: 'Bearer ' }] : [],
  };
  const { draftId } = await request<{ draftId: string }>('/api/credentials/connector-drafts', {
    connectorId,
    candidate,
    credentialScope: 'user',
    entries: secret ? { token: secret } : {},
    removeKeys: [],
  });
  if (!draftId) throw new Error('Missing draft');
  try {
    const draft = '/api/connectors/drafts/' + enc(draftId);
    const test = await request<{ success: boolean }>(draft + '/test', {});
    if (!test.success)
      throw new InputError(
        'Connection test failed. Check Inbox for a network request, then verify the address and key.',
      );
    await request(draft + '/save', {});
  } catch (error) {
    await request('/api/credentials/connector-drafts/' + enc(draftId), undefined, 'DELETE').catch(() => {});
    throw error;
  }
}

function agentFields(agent: Agent): SettingField[] {
  const fields: SettingField[] = [];
  const choices = (items: string[]) =>
    items.map((id) => ({
      id,
      label: id.charAt(0).toUpperCase() + id.slice(1),
    }));
  const persona = agent.persona;
  if (persona) {
    for (const [id, label, options] of [
      ['style', 'Style', ['professional', 'helper', 'analytical']],
      ['tone', 'Tone', ['neutral', 'friendly', 'formal', 'assertive', 'empathetic']],
      ['verbosity', 'Verbosity', ['concise', 'normal', 'detailed']],
    ] as const) {
      const value = persona[id];
      fields.push({
        id,
        label,
        value,
        section: 'Persona',
        choices: choices([...new Set([...options, ...(value ? [value] : [])])]),
      });
    }
    fields.push({
      id: 'temperature',
      label: 'Response variety (0–1)',
      section: 'Persona',
      type: 'number',
      value: String(persona.temperature ?? ''),
      required: true,
    });
  }
  for (const [id, label] of [
    ['maxRunDurationSeconds', 'Run time limit (seconds)'],
    ['hitlExpirySeconds', 'Time to review a request (seconds)'],
    ['maxParallelTools', 'Tools running at once (1–64)'],
  ] as const)
    fields.push({
      id,
      label,
      section: 'Runtime',
      type: 'number',
      value: String(agent.runtime?.[id] ?? ''),
      placeholder: 'Use Kautuka default',
    });
  for (const [id, label] of [
    ['allowMultipleToolCalls', 'Allow multiple tools in one step'],
    ['allowConcurrentInvocation', 'Run tools at the same time'],
  ] as const)
    fields.push({
      id,
      label,
      section: 'Runtime',
      choices: [
        { id: 'inherit', label: 'Use Kautuka default' },
        { id: 'enabled', label: 'On' },
        { id: 'disabled', label: 'Off' },
      ],
      value: agent.runtime?.[id] == null ? 'inherit' : agent.runtime[id] ? 'enabled' : 'disabled',
    });
  return fields;
}

function agentChanges(agent: Agent, fields: Record<string, string>): Partial<Agent> {
  const changes: Partial<Agent> = {};
  if (fields.name !== undefined) {
    if (!fields.name.trim()) throw new InputError('Enter an agent name.');
    changes.name = fields.name.trim();
  }
  if (fields.model !== undefined) changes.modelId = fields.model;
  if (fields.prompt !== undefined) changes.systemPrompt = fields.prompt;
  if (
    agent.persona &&
    ['style', 'tone', 'verbosity', 'temperature'].some((key) => fields[key] !== undefined)
  ) {
    const temperature = Number(fields.temperature ?? agent.persona.temperature);
    if (
      fields.temperature?.trim() === '' ||
      !Number.isFinite(temperature) ||
      temperature < 0 ||
      temperature > 1
    )
      throw new InputError('Response variety must be between 0 and 1.');
    changes.persona = {
      ...agent.persona,
      temperature,
      style: fields.style ?? agent.persona.style,
      tone: fields.tone ?? agent.persona.tone,
      verbosity: fields.verbosity ?? agent.persona.verbosity,
    };
  }
  const runtime = { ...agent.runtime };
  for (const key of ['maxRunDurationSeconds', 'hitlExpirySeconds', 'maxParallelTools'] as const) {
    const raw = fields[key]?.trim();
    if (raw === undefined || raw === String(runtime[key] ?? '')) continue;
    if (
      raw &&
      (!/^\d+$/.test(raw) ||
        Number(raw) > 2147483647 ||
        (key === 'maxParallelTools' && (Number(raw) < 1 || Number(raw) > 64)))
    )
      throw new InputError(
        key === 'maxParallelTools'
          ? 'Enter 1 to 64 parallel tools, or leave blank to inherit.'
          : 'Enter whole seconds, or leave blank to inherit.',
      );
    runtime[key] = raw ? Number(raw) : null;
    changes.runtime = runtime;
  }
  for (const key of ['allowMultipleToolCalls', 'allowConcurrentInvocation'] as const) {
    const value = fields[key];
    if (value === undefined) continue;
    const next = value === 'inherit' ? null : value === 'enabled';
    if (next !== (runtime[key] ?? null)) {
      runtime[key] = next;
      changes.runtime = runtime;
    }
  }
  return changes;
}

function agentTools(caller: Agent, agents: Agent[]): SettingField[] {
  const allowed = caller.approvalConfig?.agentToolIds ?? [];
  const ask = caller.approvalConfig?.approvalRequiredAgentToolIds ?? [];
  const targets = new Map(
    agents.filter((a) => a.id !== caller.id && a.toolExposure?.exposedAsTool).map((a) => [a.id, a]),
  );
  // Retain obsolete grants so the user can explicitly revoke them.
  return Array.from(new Set([...allowed, ...targets.keys()]), (id) => {
    const target = targets.get(id);
    return {
      id: 'agentTool:' + id,
      section: 'Connectors',
      label: target?.name || id,
      agentTool: {
        id,
        revision: target?.revision ?? -1,
        description: target?.toolExposure?.description,
        unavailable: !target || target.enabled === false,
        ...agentIdentity(target?.persona),
      },
      value: !allowed.includes(id) ? 'off' : ask.includes(id) ? 'ask' : 'on',
      choices: [
        { id: 'off', label: 'Disabled' },
        { id: 'ask', label: 'Ask first' },
        { id: 'on', label: 'Trusted' },
      ],
    };
  });
}

function applyAgentTools(
  current: Agent,
  latest: Agent[],
  tools: SettingField[],
  fields: Record<string, string>,
  changes: Partial<Agent>,
) {
  const exposure = fields.exposure;
  if (exposure !== undefined || fields.toolDescription !== undefined) {
    if (exposure !== undefined && !['yes', 'no'].includes(exposure))
      throw new InputError('Invalid tool exposure.');
    const description = fields.toolDescription ?? current.toolExposure?.description ?? '';
    if (description.length > 200) throw new InputError('Keep the tool description within 200 characters.');
    changes.toolExposure = {
      ...current.toolExposure,
      description,
      exposedAsTool: exposure === undefined ? !!current.toolExposure?.exposedAsTool : exposure === 'yes',
    };
  }
  const exposed = (changes.toolExposure ?? current.toolExposure)?.exposedAsTool;
  const config = { ...current.approvalConfig };
  const allowed = new Set(config.agentToolIds);
  const ask = new Set(config.approvalRequiredAgentToolIds);
  for (const field of tools) {
    const mode = fields[field.id];
    if (mode === undefined || mode === field.value) continue;
    const target = field.agentTool!;
    const fresh = latest.find((a) => a.id === target.id);
    if (!field.choices?.some((c) => c.id === mode)) throw new InputError('Invalid agent tool mode.');
    if (
      mode !== 'off' &&
      (exposed ||
        target.unavailable ||
        !fresh?.toolExposure?.exposedAsTool ||
        fresh.enabled === false ||
        fresh.id === current.id ||
        fresh.revision !== target.revision)
    )
      throw new InputError('Agent tool unavailable or changed. Refresh before granting access.');
    if (mode === 'off') allowed.delete(target.id);
    else allowed.add(target.id);
    if (mode === 'ask') ask.add(target.id);
    else ask.delete(target.id);
    changes.approvalConfig = {
      ...config,
      agentToolIds: [...allowed],
      approvalRequiredAgentToolIds: [...ask],
    };
  }
  if (exposed && allowed.size)
    throw new InputError('Disable all agent tools in Connectors before exposing this agent.');
}

export async function editors(me: Account, agents: Agent[]): Promise<Editor[]> {
  const admin = me.role.toLowerCase() === 'admin';
  const [{ models }, { connectors }, { devices }] = await Promise.all([
    request<{ models: Model[] }>('/api/settings/models'),
    request<{ connectors: Connector[] }>('/api/connectors'),
    request<{ devices: Device[] }>('/api/remote/devices'),
  ]);
  const result: Editor[] = [];
  const visible = connectors.filter((entry) => !entry.isInternalSystemConnector);
  for (const agent of agents) {
    if (!(agent.scope === 'system' ? admin : agent.ownerUserId === me.id)) continue;
    const tools = agentTools(agent, agents);
    const bindings = agent.mcpBindings ?? [];
    const permissions: SettingField[] = [];
    const policy = agent.approvalConfig;
    for (const binding of bindings) {
      const id = binding.connectorId;
      const connector = visible.find((entry) => entry.id === id);
      if (!connector) continue;
      const choices = [
        { id: 'OwnContext', label: 'No access' },
        { id: 'OwnContextWithAgentFiles', label: 'Can read' },
      ];
      if (agent.sandbox?.enabled) choices.push({ id: 'OwnContextWithEditableAgentFiles', label: 'Can edit' });
      if (binding.context === 'AgentContext')
        choices.push({ id: 'AgentContext', label: 'Within agent sandbox' });
      permissions.push({
        id: JSON.stringify([id]),
        section: 'Connectors',
        label: connector.name + ' · Agent Files',
        value: binding.context,
        choices,
      });
      const ask = policy?.requireMcpFunctionFilters?.[id] ?? [];
      const off = policy?.disabledMcpFunctions?.[id] ?? [];
      // Do not translate wildcard rules or blanket approval into a finite list of today's tools.
      if (
        [...ask, ...off].some((pattern) => pattern.includes('*')) ||
        (policy?.requireMcpIds?.includes(id) && !ask.length)
      ) {
        permissions.push({
          id: JSON.stringify([id, null]),
          section: 'Connectors',
          label: 'Connector-wide rules apply. Review these in the browser.',
          choices: [],
        });
        continue;
      }
      for (const tool of connector.toolNames ?? []) {
        permissions.push({
          id: JSON.stringify([id, tool]),
          section: 'Connectors',
          label: connector.name + ' · ' + tool,
          value: off.includes(tool) ? 'off' : ask.includes(tool) ? 'ask' : 'on',
          choices: [
            { id: 'off', label: 'Off' },
            { id: 'ask', label: 'Ask before use' },
            { id: 'on', label: 'On' },
          ],
        });
      }
    }
    const options = visible
      .filter((entry) => entry.enabled && (agent.scope === 'user' || entry.scope === 'system'))
      .map((connector) => {
        const bound = bindings.some((binding) => binding.connectorId === connector.id);
        return {
          id: 'connector:' + connector.id,
          label: (bound ? 'Remove ' : 'Allow ') + connector.name,
          confirm:
            (bound ? 'Remove ' : 'Give access to ') +
            connector.name +
            (bound ? ' from ' : ' for ') +
            agent.name +
            '?',
        };
      });
    result.push({
      item: {
        group: 'Agents',
        agent: {
          id: agent.id,
          revision: agent.revision,
          ...agentIdentity(agent.persona),
          persona: !!agent.persona,
          connectors: bindings.map((b) => visible.find((v) => v.id === b.connectorId)?.name ?? b.connectorId),
          skills: (agent.skillAttachments ?? []).map((skill) => skill.skillId + ' · ' + skill.mode),
        },
        id: 'agent-' + agent.id,
        title: agent.name,
        detail:
          (models.find((model) => model.id === agent.modelId)?.modelName ?? agent.modelId) +
          (agent.scope === 'system' ? ' · Shared agent' : ''),
        fields: [
          { id: 'name', label: 'Name', value: agent.name, required: true },
          {
            id: 'model',
            label: 'Model',
            value: agent.modelId,
            required: true,
            choices: models.map((model) => ({
              id: model.id,
              label: model.modelName + ' · ' + model.providerId,
            })),
          },
          {
            id: 'prompt',
            label: 'Instructions',
            value: agent.systemPrompt ?? '',
          },
          {
            id: 'exposure',
            label: 'Expose as tool',
            value: agent.toolExposure?.exposedAsTool ? 'yes' : 'no',
            choices: [
              { id: 'no', label: 'Off' },
              { id: 'yes', label: 'On' },
            ],
          },
          { id: 'toolDescription', label: 'Tool description', value: agent.toolExposure?.description ?? '' },
          ...tools,
          ...agentFields(agent),
          ...permissions,
        ],
        options: [
          {
            id: 'save',
            label: 'Save changes',
            confirm: 'Update ' + agent.name + '?',
          },
          ...options,
        ],
      },
      save: async (option, fields) => {
        const { agents: latest } = await request<{ agents: Agent[] }>('/api/settings/agents');
        const current = latest.find((a) => a.id === agent.id);
        if (!current || current.revision !== agent.revision)
          throw new InputError('The agent changed. Refresh and check its settings again.');
        let changes: Partial<Agent>;
        if (option === 'save') {
          changes = agentChanges(current, fields);
          applyAgentTools(current, latest, tools, fields, changes);
          for (const field of permissions) {
            const value = fields[field.id];
            if (value === undefined || value === field.value) continue;
            if (!field.choices?.some((choice) => choice.id === value))
              throw new InputError('Invalid connector choice.');
            const [id, tool] = JSON.parse(field.id) as [string, string?];
            if (!tool) {
              changes.mcpBindings = (changes.mcpBindings ?? current.mcpBindings ?? []).map((b) =>
                b.connectorId === id ? { ...b, context: value } : b,
              );
              continue;
            }
            const config = { ...(changes.approvalConfig ?? current.approvalConfig) };
            for (const [key, mode] of [
              ['disabledMcpFunctions', 'off'],
              ['requireMcpFunctionFilters', 'ask'],
            ] as const) {
              const map = { ...config[key] };
              const names = (map[id] ?? []).filter((name) => name !== tool);
              if (value === mode) names.push(tool);
              if (names.length) map[id] = names;
              else delete map[id];
              config[key] = map;
            }
            const ids = (config.requireMcpIds ?? []).filter((x) => x !== id);
            if (config.requireMcpFunctionFilters?.[id]?.length) ids.push(id);
            config.requireMcpIds = ids;
            changes.approvalConfig = config;
          }
        } else {
          const connectorId = option.slice('connector:'.length);
          const bound = bindings.some((b) => b.connectorId === connectorId);
          changes = {
            mcpBindings: bound
              ? bindings.filter((b) => b.connectorId !== connectorId)
              : [...bindings, { connectorId, context: 'OwnContext' }],
          };
        }
        const configuration: Record<string, unknown> = { ...current, ...changes };
        for (const key of ['id', 'scope', 'enabled', 'ownerUserId', 'revision']) delete configuration[key];
        await request('/api/settings/agents/' + enc(current.id), configuration, 'PUT');
      },
    });
  }

  if (admin || me.canImportConnectors)
    result.push({
      item: {
        group: 'Connectors',
        id: 'new-connector',
        title: 'Add an HTTPS connector',
        detail:
          'Connect a remote MCP server to your account. Allow it for a helper under Helpers after it passes the test.',
        fields: [
          { id: 'name', label: 'Name', required: true },
          { id: 'url', type: 'url', label: 'HTTPS address', required: true },
          { id: 'token', label: 'Bearer token (optional)', type: 'secret' },
        ],
        options: [
          {
            id: 'save',
            label: 'Test and save',
            confirm: 'Send a connection test to this address with the supplied credentials?',
          },
        ],
      },
      save: addConnector,
    });
  for (const connector of visible) {
    const action = connector.enabled ? 'Turn off' : 'Turn on';
    result.push({
      item: {
        group: 'Connectors',
        id: 'connector-' + connector.id,
        title: connector.name,
        detail: [
          connector.enabled ? 'On for your account' : 'Off for your account',
          connector.transport,
          connector.scope,
          connector.toolCount == null ? 'Tools not discovered' : connector.toolCount + ' tools',
        ].join(' · '),
        connectorInfo: [connector.description, connector.toolNames?.join(', ')].filter(Boolean).join('\n'),
        options: [
          {
            id: 'test',
            label: 'Test connection',
            confirm: 'Test ' + connector.name + ' using the saved settings and refresh its tools?',
          },
          {
            id: 'toggle',
            label: action,
            confirm: action + ' ' + connector.name + ' for your account?',
          },
        ],
      },
      save: async (option) => {
        if (option === 'test') {
          const test = await request<{ success: boolean; toolCount: number }>('/api/connectors/test', {
            id: connector.id,
            transport: connector.transport,
          });
          if (!test.success)
            throw new InputError('Connection test failed. Check credentials and network access.');
          Alert.alert('Connection successful', connector.name + ' · ' + test.toolCount + ' tools found');
          return;
        }
        await request(
          '/api/connectors/' + enc(connector.id) + '/enabled',
          { enabled: !connector.enabled },
          'PUT',
        );
      },
    });
  }
  for (const device of devices.filter((d) => d.status === 'active' && d.userId === me.id)) {
    result.push({
      item: {
        group: 'Devices',
        id: 'device-' + device.id,
        title: device.label,
        detail: 'Paired phone · ' + device.id.slice(-8),
        options: [
          {
            id: 'remove',
            label: 'Remove phone',
            confirm:
              'Revoke this phone’s access? You may disconnect your current phone. Remove its network identity separately in Tailscale.',
          },
        ],
      },
      save: async () => {
        await request('/api/remote/devices/' + enc(device.id), undefined, 'DELETE');
      },
    });
  }
  if (!admin) return result;
  const [{ providers }, { providerTypes }] = await Promise.all([
    request<{ providers: Provider[] }>('/api/settings/providers'),
    request<{ providerTypes: ProviderType[] }>('/api/settings/provider-types'),
  ]);
  result.push({
    item: {
      group: 'Providers',
      id: 'add-provider',
      title: 'Add a provider',
      detail: 'Shared by this installation.',
      fields: [
        {
          id: 'type',
          label: 'Provider type',
          required: true,
          choices: providerTypes.map((p) => ({
            id: p.type,
            label: p.friendlyName,
          })),
        },
        { id: 'address', label: 'Base address (if required)', type: 'url' },
        { id: 'key', label: 'API key (if required)', type: 'secret' },
      ],
      options: [
        {
          id: 'add',
          label: 'Save provider',
          confirm: 'Add this provider for everyone?',
        },
      ],
    },
    save: async (_, fields) => {
      const type = providerTypes.find((p) => p.type === fields.type);
      if (!type) throw new InputError('Select a provider type.');
      const address = fields.address?.trim() || type.defaultBaseUrl;
      if (type.requiresBaseUrl && !address) throw new InputError('This provider requires a base address.');
      if (type.requiresApiKey && !fields.key?.trim())
        throw new InputError('This provider requires an API key.');
      if (fields.key?.trim() && address && !/^https:\/\//i.test(address))
        throw new InputError('Use HTTPS for a provider with an API key.');
      await providerSave({
        id: '',
        type: type.type,
        settings: {
          base_url: address || null,
          api_key: fields.key?.trim() || null,
          http_timeout_seconds: null,
        },
      });
    },
  });
  for (const provider of providers) {
    const { id, type, settings } = provider;
    result.push({
      item: {
        group: 'Providers',
        id: 'provider-' + id,
        title: id,
        detail: [type, settings.base_url].filter(Boolean).join(' · '),
        fields: [
          {
            id: 'api_key',
            label: 'New API key',
            type: 'secret',
            required: true,
          },
        ],
        options: [
          {
            id: 'replace',
            label: 'Replace key',
            confirm: 'Change the credential for every helper using ' + id + '?',
          },
        ],
      },
      save: async (_, fields) => {
        if (!fields.api_key?.trim()) throw new Error('Missing credential');
        await providerSave({
          id,
          type,
          settings: { ...settings, api_key: fields.api_key.trim() },
        });
      },
    });
  }
  if (providers.length)
    result.push({
      item: {
        group: 'Models',
        id: 'new-model',
        title: 'Add a model',
        detail: 'Use the exact model name supplied by the provider.',
        fields: [
          {
            id: 'provider',
            label: 'Provider',
            required: true,
            choices: providers.map((p) => ({ id: p.id, label: p.id })),
          },
          { id: 'name', label: 'Model name', required: true },
        ],
        options: [{ id: 'add', label: 'Add model' }],
      },
      save: async (_, fields) => {
        await request('/api/settings/models/save', {
          id: 'model-' + (await native.requestId()),
          providerId: fields.provider,
          modelName: fields.name?.trim(),
          settings: {},
        });
      },
    });
  for (const model of models) {
    result.push({
      item: {
        group: 'Models',
        id: 'model-' + model.id,
        title: model.id,
        detail: model.providerId + ' · ' + model.modelName,
        fields: [
          {
            id: 'modelName',
            label: 'Model name',
            value: model.modelName,
            required: true,
          },
        ],
        options: [
          {
            id: 'save',
            label: 'Save model',
            confirm: 'Change the model for every helper using ' + model.id + '?',
          },
        ],
      },
      save: async (_, fields) => {
        if (!fields.modelName?.trim()) throw new Error('Missing model name');
        await request('/api/settings/models/save', {
          id: model.id,
          providerId: model.providerId,
          settings: model.settings,
          modelName: fields.modelName.trim(),
        });
      },
    });
  }
  return result;
}
