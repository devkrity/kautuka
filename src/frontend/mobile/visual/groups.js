// Synthetic data for the offline Android visual build only.
const names = ['My Assistant', 'Roller', 'Atlas', 'Pip'];
const choices = names.map((label, index) => ({ id: String(index), label }));

export async function mockGroup(name, selected) {
  const row = (id, title, detail, options = [], fields = []) => ({
    group: name,
    id,
    title,
    detail,
    options,
    fields,
  });
  const action = (id, label, confirm) => ({ id, label, confirm });
  switch (name) {
    case 'Memory': {
      if (selected) {
        const helper = names[Number(selected)];
        if (!helper) return [];
        return [
          row(
            'preferences:' + selected,
            helper + ' · Memory permissions',
            'Use personal notes · On\nShare helper notes · Off\nUse shared notes and chats · On',
            [action('save', 'Save memory permissions')],
            ['Use my personal memories', 'Share this agent’s notes', 'Use shared notes and chats'].map(
              (label, i) => ({
                id: 'flag' + i,
                label,
                value: i === 1 ? 'no' : 'yes',
                choices: [
                  { id: 'yes', label: 'On' },
                  { id: 'no', label: 'Off' },
                ],
              }),
            ),
          ),
          row(
            'memory:planning',
            helper + ' · Weekly planning',
            'Keep Monday mornings free for studio work.',
            [action('copy', 'Save a personal copy')],
          ),
          row('history:0', helper + ' · Plan the studio move', 'Chat kept private from other helpers', [
            action('share', 'Share this chat'),
          ]),
          row('history:1', helper + ' · Weekly priorities', 'Chat shared with allowed helpers', [
            action('revoke', 'Stop sharing this chat'),
          ]),
        ];
      }
      return [
        ['Morning routine', 'Keep the first hour of each day free for focused work.', 'Work'],
        ['Travel plans', 'Choose a train over a flight for short trips.', 'Travel'],
        ['Meeting notes', 'Start each summary with decisions and next steps.', 'Writing'],
        ['Studio supplies', 'Use recycled paper for draft prints.', 'Studio'],
      ].map(([title, content, category], i) =>
        row(
          'personal:' + i,
          title,
          'Personal · ' + content,
          [action('save', 'Save personal memory'), action('remove', 'Delete personal memory')],
          [
            { id: 'title', label: 'Title', value: title },
            { id: 'content', label: 'Content', value: content, required: true },
            { id: 'category', label: 'Category', value: category },
          ],
        ),
      );
    }
    case 'Channels':
      return [
        ...['Telegram', 'Slack'].map((title, i) =>
          row(
            'channel-' + title.toLowerCase(),
            title,
            i ? 'Configured · Account link needed' : 'Configured',
            [
              action('save', 'Save settings'),
              i ? action('pair', 'Get Slack pairing code') : action('test', 'Send test message'),
              action('suspend', 'Suspend channel'),
            ],
            [
              { id: 'bot', label: 'Bot token', type: 'secret', placeholder: 'Leave blank to keep it' },
              {
                id: i ? 'app' : 'chat',
                label: i ? 'Socket Mode app token' : 'Private Telegram chat ID',
                type: 'secret',
                placeholder: 'Leave blank to keep it',
              },
              { id: 'agent', label: 'Default agent', value: '0', choices },
              {
                id: 'mode',
                label: 'Channel sync',
                value: 'mirror',
                choices: [
                  { id: 'mirror', label: 'Mirror completed replies' },
                  { id: 'hitl', label: 'Approvals and final reply' },
                ],
              },
            ],
          ),
        ),
        row(
          'channel-mirroring',
          'Message delivery',
          'Check the destinations shown in a chat before sending a message.',
        ),
      ];
    case 'Workflows':
      return [
        row(
          'workflow:create',
          'Create a workflow',
          'Give one helper a repeatable task. You review the result each time.',
          [action('create', 'Create workflow')],
          [
            { id: 'name', label: 'Workflow name', required: true },
            { id: 'agent', label: 'Helper', required: true, choices },
            { id: 'task', label: 'Instructions', required: true },
          ],
        ),
        row(
          'workflow:brief',
          'Monday briefing',
          'My Assistant\nLatest run · completed\nScheduled · Australia/Brisbane',
          [action('run', 'Run now')],
        ),
        row(
          'workflow:move',
          'Studio move checklist',
          'Atlas → Pip\nLatest run · waiting for review',
          [action('run', 'Run now'), action('schedule', 'Add schedule')],
          [
            {
              id: 'frequency',
              label: 'Repeat',
              value: 'daily',
              choices: [
                { id: 'daily', label: 'Every day' },
                { id: 'weekdays', label: 'Weekdays' },
              ],
            },
            { id: 'time', label: 'Schedule time in your Kautuka time zone (24-hour)', value: '09:00' },
          ],
        ),
        row(
          'workflow:quotes',
          'Compare supplier quotes',
          'Atlas\nNo recent runs\nUse your computer to run this workflow.',
        ),
      ];
    case 'Members':
      return [
        row('maya', 'Maya', 'maya · admin · Active'),
        row(
          'jamie',
          'Jamie',
          'jamie · user · Active',
          [action('save', 'Save import permissions')],
          ['Import connectors', 'Import skills'].map((label, i) => ({
            id: 'perm' + i,
            label,
            value: i ? 'no' : 'yes',
            choices: [
              { id: 'no', label: 'Not allowed' },
              { id: 'yes', label: 'Allowed' },
            ],
          })),
        ),
        row('alex', 'Alex', 'alex · user · Inactive'),
      ];
    case 'Skills':
      return [
        row('import-skill', 'Install a skill', 'Choose a trusted ZIP for your personal library.', [
          action('import', 'Choose ZIP'),
        ]),
        row('planning', 'Weekly planning', 'Available · Organise tasks and check deadlines.'),
        row('notes', 'Research notes', 'Disabled · Collect notes from a brief.'),
      ];
    default:
      return [];
  }
}
