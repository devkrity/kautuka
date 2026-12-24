import { Alert } from 'react-native';
import { channelEditors } from './channelEditors';
import { request } from './gateway';

jest.mock('./gateway', () => ({ request: jest.fn() }));

const call = jest.mocked(request);
const me = { id: 'owner', username: 'Sam', role: 'user' };
const agent = {
  id: 'mine',
  name: 'Helper',
  ownerUserId: 'owner',
  scope: 'user',
  modelId: 'model',
  revision: 1,
  mcpBindings: [],
};
const base = '/api/settings/me/channels';
const defaults = { mode: 'mirror', agent: 'mine' };

beforeEach(() => {
  call.mockReset();
  jest.spyOn(Alert, 'alert').mockImplementation(() => {});
});
afterEach(() => jest.restoreAllMocks());

it('distinguishes a paused service from an overriding network block for administrators', async () => {
  call.mockResolvedValueOnce({ channels: [] }).mockResolvedValueOnce({
    services: [
      { serviceId: 'slack', granted: 0, effective: 0 },
      { serviceId: 'telegram', granted: 1, effective: 0 },
    ],
  });
  const [telegram, slack] = await channelEditors({ ...me, role: 'admin' }, [agent]);
  expect(telegram?.item.detail).toContain('Blocked by network policy');
  expect(slack?.item.detail).toContain('Slack network access is off');
  expect(slack?.item.detail).toContain('Service network access');
});

test('uses only the signed-in account, excludes dedicated bots and keeps saved credentials off the phone', async () => {
  call
    .mockResolvedValueOnce({
      channels: [
        {
          providerKey: 'telegram',
          registrationId: 'telegram:owner:default',
          status: 'ACTIVE',
          botConfigured: true,
          paired: true,
          settings: { bot_token: 'bot-secret', channel_device_id: '12345' },
          defaultTargetId: 'mine',
          hitlTetherMode: 'hitl',
        },
        {
          providerKey: 'telegram',
          registrationId: 'telegram:owner:agent:dedicated',
          status: 'ACTIVE',
        },
        {
          providerKey: 'slack',
          registrationId: 'slack:other:default',
          status: 'ACTIVE',
          botConfigured: true,
        },
      ],
    })
    .mockResolvedValueOnce({ success: true });
  const [telegram, slack] = await channelEditors(me, [
    agent,
    { ...agent, id: 'dedicated' },
    { ...agent, id: 'other', ownerUserId: 'other' },
  ]);
  expect(JSON.stringify(telegram.item)).not.toMatch(/bot-secret|12345/);
  expect(telegram.item.fields?.find((f) => f.id === 'agent')?.choices).toEqual([
    { id: 'mine', label: 'Helper' },
  ]);
  expect(telegram.item.fields?.find((f) => f.id === 'mode')?.value).toBe('hitl');
  expect(slack.item.fields?.find((f) => f.id === 'bot')?.required).toBe(true);
  await telegram.save('save', {
    ...defaults,
    bot: '',
    chat: '',
    owner_user_id: 'other',
  });
  expect(call).toHaveBeenLastCalledWith(
    base + '/telegram',
    {
      settings: {},
      defaultTargetType: 'agent',
      defaultTargetId: 'mine',
      hitlTetherMode: 'mirror',
    },
    'PUT',
  );
});

test('Telegram requires a private destination and masks both inputs', async () => {
  call.mockResolvedValueOnce({ channels: [] }).mockResolvedValueOnce({ success: true });
  const [telegram] = await channelEditors(me, [agent]);
  expect(telegram.item.fields?.filter((f) => f.type === 'secret').map((f) => f.id)).toEqual(['bot', 'chat']);
  await expect(telegram.save('save', { ...defaults, bot: '123:abc', chat: '-100' })).rejects.toThrow(
    'private',
  );
  expect(call).toHaveBeenCalledTimes(1);
  await telegram.save('save', { ...defaults, bot: ' 123:abc ', chat: '876' });
  expect(call).toHaveBeenLastCalledWith(
    base + '/telegram',
    expect.objectContaining({
      settings: { bot_token: '123:abc', channel_device_id: '876' },
    }),
    'PUT',
  );
});

test('Slack checks token types and shows the one-time code only after a successful save', async () => {
  call
    .mockResolvedValueOnce({ channels: [] })
    .mockResolvedValueOnce({ success: true })
    .mockResolvedValueOnce({ code: '001234' });
  const [, slack] = await channelEditors(me, [agent]);
  await expect(slack.save('save', { ...defaults, app: 'xapp-fake', bot: 'xoxp-personal' })).rejects.toThrow(
    'bot token',
  );
  expect(call).toHaveBeenCalledTimes(1);
  await slack.save('save', {
    ...defaults,
    app: 'xapp-fake',
    bot: 'xoxb-fake',
    chat: 'other',
  });
  expect(call).toHaveBeenNthCalledWith(
    2,
    base + '/slack',
    expect.objectContaining({
      settings: { app_token: 'xapp-fake', bot_token: 'xoxb-fake' },
    }),
    'PUT',
  );
  expect(call).toHaveBeenLastCalledWith(base + '/slack/pairing', {});
  expect(Alert.alert).toHaveBeenCalledWith('Link Slack', expect.stringContaining('001234'));
  expect(JSON.stringify(slack.item)).not.toMatch(/001234|xapp-fake|xoxb-fake/);
});

test('rejection does not reveal provider errors or request a pairing code', async () => {
  call
    .mockResolvedValueOnce({ channels: [] })
    .mockResolvedValueOnce({ success: false, detail: 'xoxb-private' });
  const [, slack] = await channelEditors(me, [agent]);
  await expect(slack.save('save', { ...defaults, app: 'xapp-key', bot: 'xoxb-private' })).rejects.toThrow(
    'Connection failed.',
  );
  expect(call).toHaveBeenCalledTimes(2);
  expect(Alert.alert).not.toHaveBeenCalled();
});

test('lifecycle and test actions never forward typed secrets or allow deletion', async () => {
  call.mockResolvedValueOnce({
    channels: [
      {
        providerKey: 'slack',
        registrationId: 'slack:owner:default',
        status: 'ACTIVE',
        paired: true,
        botConfigured: true,
        appConfigured: true,
      },
    ],
  });
  const [, slack] = await channelEditors(me, [agent]);
  await slack.save('test', { bot: 'secret' });
  expect(call).toHaveBeenLastCalledWith(base + '/slack/test-message', {});
  await slack.save('suspend', { bot: 'secret' });
  expect(call).toHaveBeenLastCalledWith(base + '/slack/lifecycle', {
    transition: 'suspend',
  });
  await expect(slack.save('remove', {})).rejects.toThrow();
  expect(call).toHaveBeenCalledTimes(3);
});
