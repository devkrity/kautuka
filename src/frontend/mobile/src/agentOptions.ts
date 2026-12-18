import type { Agent } from './gateway';
import type { SettingField } from './client';
import { request } from './gateway';

export type Skill = { id: string; name: string; description: string; enabled: boolean; packageHash: string };
type Channel = { providerKey: string; registrationId?: string; status: string; paired?: boolean };
type Channels = { channels: Channel[]; success: boolean };
export const getChannels = () => request<Channels>('/api/settings/me/channels');
export const getSkills = () => request<{ skills: Skill[] }>('/api/skills');

export function channelStatus(catalog: Channels | undefined, id: string) {
  if (!catalog?.channels) return;
  function find(key: string, suffix: string) {
    return catalog?.channels.find((c) => c.providerKey === key && c.registrationId?.endsWith(suffix));
  }
  const active = (c?: Channel) => !!c && ['ACTIVE', 'PROVISIONING'].includes(c.status);
  const telegram = find('telegram', ':default');
  return {
    telegram: !!telegram?.paired,
    separate: active(find('telegram', ':agent:' + id)),
    slack: active(find('slack', ':default')),
  };
}

export function modeOf(mode: string | number) {
  switch (String(mode).toLowerCase().replace(/[-_]/g, '')) {
    case '1':
    case 'trusted':
      return 'trusted';
    case '2':
    case 'requireapproval':
      return 'require_approval';
    case '0':
    case 'disabled':
      return 'disabled';
    default:
      return 'unknown';
  }
}

export const skillModes = [
  { id: 'disabled', label: 'Disabled' },
  { id: 'require_approval', label: 'Ask first' },
  { id: 'trusted', label: 'Trusted' },
];
export const skillContexts = [
  { id: 'OwnContext', label: 'Isolated' },
  { id: 'OwnContextWithAgentFiles', label: 'Isolated with agent files' },
  { id: 'AgentContext', label: 'Inside agent sandbox' },
];
export function skillFields(agent: Agent, catalog: Skill[]): SettingField[] {
  const attached = new Map(agent.skillAttachments?.map((a) => [a.skillId, a]));
  const available = new Map(catalog.map((s) => [s.id, s]));
  return Array.from(new Set([...attached.keys(), ...available.keys()])).flatMap((id) => {
    const current = attached.get(id);
    const skill = available.get(id);
    const name = skill?.name || id;
    const mode = modeOf(current?.mode ?? 'disabled');
    const context = current?.context ?? 'OwnContext';
    const usable = !!skill?.enabled && mode !== 'unknown' && skillContexts.some((c) => c.id === context);
    return [
      {
        id: 'skill:' + id,
        section: 'Skills',
        label: name,
        value: mode,
        skill: { name, description: skill?.description ?? '', available: usable },
        choices: usable ? skillModes : skillModes.slice(0, 1),
      },
      {
        id: 'context:' + id,
        section: 'Skills',
        label: name + ' · Access',
        value: context,
        choices: skillContexts,
      },
    ] as SettingField[];
  });
}
