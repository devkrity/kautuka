import { Alert } from 'react-native';
import type { Setting } from './client';
import { ApiError, enc, native, request, type Account, type Agent, type Device } from './gateway';

type Provider = { id: string; type: string; settings: Record<string, unknown> };
type ProviderType = {
  type: string;
  friendlyName: string;
  requiresApiKey: boolean;
  requiresBaseUrl: boolean;
  defaultBaseUrl?: string;
};
type Model = { id: string; modelName: string; providerId: string; settings: Record<string, unknown> };
type Connector = {
  id: string;
  name: string;
  enabled: boolean;
  scope: string;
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
  await request(route, { ...body, networkPermission: { destination, port, allowLan, revision } });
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
    const bindings = agent.mcpBindings ?? [];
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
        group: 'Helpers',
        id: 'agent-' + agent.id,
        title: agent.name,
        detail: agent.modelId + (agent.scope === 'system' ? ' · Shared helper' : ''),
        fields: [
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
          { id: 'prompt', label: 'Instructions', value: agent.systemPrompt ?? '' },
        ],
        options: [
          { id: 'save', label: 'Save model and instructions', confirm: 'Update ' + agent.name + '?' },
          ...options,
        ],
      },
      save: async (option, fields) => {
        const { agents: latest } = await request<{ agents: Agent[] }>('/api/settings/agents');
        const current = latest.find((a) => a.id === agent.id);
        if (!current || current.revision !== agent.revision)
          throw new InputError('The helper changed. Refresh and check its settings again.');
        let changes: Partial<Agent>;
        if (option === 'save') changes = { modelId: fields.model, systemPrompt: fields.prompt };
        else {
          const connectorId = option.slice('connector:'.length);
          const bound = bindings.some((b) => b.connectorId === connectorId);
          changes = {
            mcpBindings: bound
              ? bindings.filter((b) => b.connectorId !== connectorId)
              : [...bindings, { connectorId, context: 'OwnContext' }],
          };
        }
        const { id, scope, enabled, ownerUserId, revision, ...configuration } = current;
        await request('/api/settings/agents/' + enc(id), { ...configuration, ...changes }, 'PUT');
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
        detail: connector.enabled ? 'On for your account' : 'Off for your account',
        options: [
          { id: 'toggle', label: action, confirm: action + ' ' + connector.name + ' for your account?' },
        ],
      },
      save: async () => {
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
          choices: providerTypes.map((p) => ({ id: p.type, label: p.friendlyName })),
        },
        { id: 'address', label: 'Base address (if required)', type: 'url' },
        { id: 'key', label: 'API key (if required)', type: 'secret' },
      ],
      options: [{ id: 'add', label: 'Save provider', confirm: 'Add this provider for everyone?' }],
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
        fields: [{ id: 'api_key', label: 'New API key', type: 'secret', required: true }],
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
        await providerSave({ id, type, settings: { ...settings, api_key: fields.api_key.trim() } });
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
        fields: [{ id: 'modelName', label: 'Model name', value: model.modelName, required: true }],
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
