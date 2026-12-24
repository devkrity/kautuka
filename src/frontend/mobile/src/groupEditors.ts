import { type Editor, InputError } from './editors';
import { request, enc, native, type Account, type Agent } from './gateway';
import { getSkills } from './agentOptions';
import { channelEditors } from './channelEditors';
import { workflowEditors } from './workflowEditors';
import { memoryEditors } from './memoryEditors';

type Member = {
  id: string;
  name: string;
  username: string;
  role: string;
  active: boolean;
  canImportConnectors: boolean;
  canImportSkills: boolean;
};
const members = async () => (await request<{ members: Member[] }>('/api/remote/members')).members;
const permissions = ['canImportConnectors', 'canImportSkills'] as const;
function memberEditor(member: Member): Editor {
  const editable = member.active && member.role.toLowerCase() !== 'admin';
  return {
    item: {
      id: 'member:' + member.id,
      group: 'Members',
      title: member.name || member.username,
      detail: [member.username, member.role, member.active ? 'Active' : 'Inactive'].join(' · '),
      fields: editable
        ? permissions.map((id, i) => ({
            id,
            label: i ? 'Import skills' : 'Import connectors',
            value: member[id] ? 'yes' : 'no',
            choices: [
              { id: 'no', label: 'Not allowed' },
              { id: 'yes', label: 'Allowed' },
            ],
          }))
        : [],
      options: editable
        ? [
            {
              id: 'save',
              label: 'Save import permissions',
              confirm: 'Change what ' + member.username + ' can install?',
            },
          ]
        : [],
    },
    save: async (_, fields) => {
      const current = (await members()).find((x) => x.id === member.id);
      if (
        !editable ||
        !current ||
        !current.active ||
        current.role !== member.role ||
        permissions.some((k) => current[k] !== member[k] || !['yes', 'no'].includes(fields[k] ?? ''))
      )
        throw new InputError('Member permissions changed. Refresh to review.');
      await request(
        '/api/settings/users/' + enc(member.id) + '/import-permissions',
        Object.fromEntries(permissions.map((k) => [k, fields[k] === 'yes'])),
        'PUT',
      );
    },
  };
}
async function skills(me: Account): Promise<Editor[]> {
  const rows: Editor[] = [];
  if (me.canImportSkills || me.role.toLowerCase() === 'admin')
    rows.push({
      item: {
        id: 'import-skill',
        group: 'Skills',
        title: 'Install a skill',
        detail: 'Choose a trusted ZIP for your personal library.',
        options: [
          {
            id: 'import',
            label: 'Choose ZIP',
            confirm:
              'The selected package will be validated and installed. Only choose files you trust. You can grant access later in agent settings.',
          },
        ],
      },
      save: async () => {
        const result = await native.upload('/api/skills/import').catch(() => {
          throw new InputError(
            'Could not confirm installation. Refresh Skills and check for an existing package before retrying.',
          );
        });
        if (result === null) throw new InputError('No package selected.');
        if (JSON.parse(result).success !== true)
          throw new InputError('Refresh Skills to verify installation.');
      },
    });
  for (const skill of (await getSkills()).skills)
    rows.push({
      item: {
        id: 'installed:' + skill.id,
        group: 'Skills',
        title: skill.name,
        detail: (skill.enabled ? 'Available' : 'Disabled') + ' · ' + skill.description,
        options: [],
      },
      save: async () => {},
    });
  return rows;
}
export async function groupEditors(
  name: string,
  me: Account,
  agents: Agent[],
  selected: string,
): Promise<Editor[]> {
  switch (name) {
    case 'Memory':
      return memoryEditors(me, agents, selected);
    case 'Workflows':
      return workflowEditors(me, agents);
    case 'Channels':
      return channelEditors(me, agents);
    case 'Members':
      if (me.role.toLowerCase() === 'admin') return (await members()).map(memberEditor);
      break;
    case 'Skills':
      return skills(me);
  }
  throw new InputError('This section is unavailable.');
}
