import { Alert } from 'react-native';
import { InputError, type Editor } from './editors';
import { request, type Account, type Agent } from './gateway';
import type { SettingField } from './client';

const base = '/api/settings/me/channels';
type Provider = 'slack' | 'telegram';
type Channel = {
  providerKey: Provider;
  registrationId?: string;
  status: string;
  botConfigured?: boolean;
  appConfigured?: boolean;
  paired?: boolean;
  hitlTetherMode?: string;
  defaultTargetId?: string;
};
type Catalog = { channels: Channel[]; success: boolean };

function secret(id: string, label: string, configured: boolean, hint: string): SettingField {
  return {
    id,
    label,
    type: 'secret',
    required: !configured,
    placeholder: configured ? 'Leave blank to keep it' : hint,
  };
}

async function pairSlack() {
  const { code } = await request<{ code: string }>(base + '/slack/pairing', {});
  if (typeof code !== 'string' || !/^[0-9]{6}$/.test(code))
    throw new InputError('Request a new Slack pairing code.');
  // Keep the short-lived code out of settings, notifications and clipboard history.
  Alert.alert(
    'Link Slack',
    'Send ' + code + ' in a private message to your Kautuka bot in Slack. Then refresh Channels.',
  );
}

export async function channelEditors(me: Account, agents: Agent[]): Promise<Editor[]> {
  type Service = { serviceId: string; granted: number; effective: number };
  const [{ channels }, policy] = await Promise.all([
    request<Catalog>(base),
    me.role.toLowerCase() === 'admin'
      ? request<{ services: Service[] }>('/api/network-access/rules').catch(() => undefined)
      : undefined,
  ]);
  const providers: Provider[] = ['telegram', 'slack'];
  return providers.map((provider): Editor => {
    const slack = provider === 'slack';
    const name = slack ? 'Slack' : 'Telegram';
    const route = base + '/' + provider;
    const registration = provider + ':' + me.id + ':default';
    const current = channels.find((c) => c.providerKey === provider && c.registrationId === registration);
    const active = current?.status === 'ACTIVE';
    const recover = ['SUSPENDED', 'ERROR', 'RECOVERY_REQUIRED', 'DELETED'].includes(current?.status ?? '');
    const available = agents.filter(
      (agent) =>
        agent.enabled !== false &&
        (agent.scope === 'system' || agent.ownerUserId === me.id) &&
        !channels.some(
          (c) =>
            c.registrationId === provider + ':' + me.id + ':agent:' + agent.id &&
            ['ACTIVE', 'PROVISIONING'].includes(c.status),
        ),
    );
    const fields: SettingField[] = [
      ...(slack ? [secret('app', 'Socket Mode app token', !!current?.appConfigured, 'xapp-…')] : []),
      secret('bot', 'Bot token', !!current?.botConfigured, slack ? 'xoxb-…' : 'Token from BotFather'),
      ...(!slack
        ? [
            secret(
              'chat',
              'Private Telegram chat ID',
              !!current?.paired,
              'Positive number from your private chat',
            ),
          ]
        : []),
      ...(available.length
        ? [
            {
              id: 'agent',
              label: 'Default agent',
              value: available.find((a) => a.id === current?.defaultTargetId)?.id ?? available[0].id,
              choices: available.map((a) => ({
                id: a.id,
                label: a.name || a.id,
              })),
            },
          ]
        : []),
      {
        id: 'mode',
        label: 'Channel sync',
        value: current?.hitlTetherMode === 'hitl' ? 'hitl' : 'mirror',
        choices: [
          { id: 'mirror', label: 'Mirror completed replies' },
          { id: 'hitl', label: 'Approvals and final reply' },
        ],
      },
    ];
    const service = policy?.services?.find((entry) => entry.serviceId === provider);
    const detail = recover
      ? 'Recover this channel before updating settings.'
      : active
      ? current?.paired
        ? 'Configured'
        : 'Configured · Account link needed'
      : slack
      ? 'Enable Socket Mode and install your Slack app. Then enter both tokens.'
      : 'Create a bot with BotFather, start a private chat, then enter the bot token and chat ID.';
    const options = recover
      ? [{ id: 'recover', label: 'Start recovery' }]
      : [
          {
            id: 'save',
            label: active ? 'Save settings' : 'Connect ' + name,
            confirm: 'Use these settings for your ' + name + ' account?',
          },
          ...(active && slack ? [{ id: 'pair', label: 'Get Slack pairing code' }] : []),
          ...(active && current?.paired
            ? [
                {
                  id: 'test',
                  label: 'Send test message',
                  confirm: 'Send a test to your saved ' + name + ' conversation?',
                },
              ]
            : []),
          ...(active
            ? [
                {
                  id: 'suspend',
                  label: 'Suspend channel',
                  confirm: 'Pause this channel and keep its saved settings?',
                },
              ]
            : []),
        ];
    return {
      item: {
        id: 'channel-' + provider,
        group: 'Channels',
        title: name,
        detail:
          service?.effective === 0
            ? (service.granted ? 'Blocked by network policy.' : name + ' network access is off.') +
              ' Review Settings → Advanced → Service network access in the browser. ' + detail
            : detail,
        fields: recover ? [] : fields,
        options,
      },
      save: async (option, input) => {
        if (!options.some((o) => o.id === option))
          throw new InputError('Refresh Channels before trying again.');
        if (option === 'pair') return pairSlack();
        if (option === 'test') {
          await request(route + '/test-message', {});
          return;
        }
        if (option !== 'save') {
          await request(route + '/lifecycle', { transition: option });
          return;
        }
        const bot = input.bot?.trim();
        const app = input.app?.trim();
        const chat = input.chat?.trim();
        const settings: Record<string, string> = {};
        if ((!bot && !current?.botConfigured) || (bot && !(slack ? /^xoxb-\S+$/ : /^\d+:\S+$/).test(bot)))
          throw new InputError('Enter a valid ' + name + ' bot token.');
        if (bot) settings.bot_token = bot;
        if (slack) {
          if ((!app && !current?.appConfigured) || (app && !/^xapp-\S+$/.test(app)))
            throw new InputError('Enter a Slack app token starting with xapp-.');
          if (app) settings.app_token = app;
        } else {
          if ((!chat && !current?.paired) || (chat && !/^[1-9]\d{0,15}$/.test(chat)))
            throw new InputError('Enter your private Telegram chat ID, not a group ID.');
          if (chat) settings.channel_device_id = chat;
        }
        if (
          !['mirror', 'hitl'].includes(input.mode) ||
          (available.length && !available.some((a) => a.id === input.agent))
        )
          throw new InputError('Check the agent and sync options.');
        const result = await request<Catalog>(
          route,
          {
            settings,
            defaultTargetType: available.length ? 'agent' : null,
            defaultTargetId: available.length ? input.agent : null,
            hitlTetherMode: input.mode,
          },
          'PUT',
        );
        if (result.success !== true)
          throw new InputError('Connection failed. Check the tokens and channel access on your computer.');
        if (slack && (!current?.paired || app || bot)) {
          try {
            await pairSlack();
          } catch {
            throw new InputError('Slack settings saved. Refresh Channels and request a new pairing code.');
          }
        }
      },
    };
  });
}
