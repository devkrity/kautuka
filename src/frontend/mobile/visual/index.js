import { Journal } from '../src/journal';
import { mockGroup } from './groups';
// Offline only. Reuse the app and settings projection, without importing its live adapter.
import React from 'react';
import { AppRegistry, DeviceEventEmitter, NativeModules } from 'react-native';
import { SafeAreaProvider } from 'react-native-safe-area-context';
import { MobileApp } from '../src/MobileApp';
import { agentIdentity } from '../src/client';
import { editors } from '../src/editors';

const agents = ['My Assistant', 'Roller', 'Atlas', 'Pip'].map((name, i) => ({
  name,
  id: String(i),
  ownerUserId: 'maya',
  scope: 'user',
  toolExposure: { exposedAsTool: i === 1, description: i === 1 ? 'Roll dice for a game.' : '' },
  approvalConfig: i === 0 ? { agentToolIds: ['1'], approvalRequiredAgentToolIds: ['1'] } : {},
  modelId: 'everyday',
  revision: 1,
  systemPrompt: 'Help organise my week. Ask before sending email or moving meetings.',
  persona: {
    icon: ['✨', '🔍', '🧭', '📝'][i],
    color: ['#7C3AED', '#2563EB', '#0F766E', '#EA580C'][i],
    style: 'helper',
    tone: 'friendly',
    verbosity: 'concise',
    temperature: 0.5,
  },
  sandbox: { enabled: true },
  mcpBindings: [{ connectorId: 'office', context: 'OwnContext' }],
  skillAttachments: [{ skillId: 'weekly-planning', mode: 2, context: 'OwnContext' }],
}));
const data = {
  skills: [
    {
      id: 'weekly-planning',
      name: 'Weekly planning',
      description: 'Organise tasks and check deadlines.',
      enabled: true,
      packageHash: 'example',
    },
    {
      id: 'research',
      name: 'Research notes',
      description: 'Collect notes from a brief.',
      enabled: true,
      packageHash: 'test',
    },
  ],
  channels: [
    { providerKey: 'telegram', status: 'ACTIVE', paired: true, registrationId: 'test:default' },
    { providerKey: 'slack', status: 'ACTIVE', registrationId: 'team:default' },
  ],
  models: [{ id: 'everyday', modelName: 'Gemma 4', providerId: 'Studio' }],
  connectors: ['Office documents', 'Calendar', 'Mail'].map((name, i) => ({
    name,
    id: i ? name : 'office',
    enabled: i !== 2,
    scope: 'personal',
    transport: 'HTTP',
    toolCount: 2,
    description: 'Read and organise your documents.',
    toolNames: ['search', 'read'],
  })),
  devices: [{ id: 'demo1234', userId: 'maya', label: 'Pixel 9', status: 'active' }],
  providers: [{ id: 'Studio', settings: {}, type: 'Ollama' }],
  providerTypes: [{ type: 'ollama', friendlyName: 'Ollama' }],
};
const native = NativeModules.Kautuka;
native.request = async () => ({ status: 200, body: JSON.stringify(data) });
native.scanInvitation = async () => null;
let review = false;
native.invitationReview = async () =>
  review ? { handle: 'review:demo', peer: 'juniper.example', remainingMs: 120000 } : null;
native.dismissInvitation = () => {
  review = false;
};
const noop = async () => {};
const time = (minutes) => new Date(Date.now() - minutes * 60000).toISOString();
function fixture(page, settings) {
  review = page === 'review';
  const enabled = page === 'alerts';
  native.privacySettings = async () => ({
    lock: enabled,
    alerts: enabled,
    connectionAlerts: false,
    theme: 'System',
  });
  const sessions = [
    'Plan the studio move',
    'Weekly priorities',
    'Compare delivery quotes',
    'Travel ideas for autumn',
    'Summarise meeting notes',
    'Refresh the project timeline',
    'Friday reading list',
  ].map((title, i) => {
    const agent = agents[[0, 1, 0, 2, 1, 3, 0][i]];
    return {
      title,
      id: String(i),
      agentId: agent.id,
      agentName: agent.name,
      updatedAt: time(i * i * 95),
      destinations: i ? [] : ['Telegram · Direct message'],
    };
  });
  const running = page === 'running';
  if (running) sessions[0].activeRootRunId = 'run';
  const decisions = [
    'Review an outgoing email',
    'maps.example:443',
    'Pair a new phone',
    'Continue the weekly report',
  ].map((title, i) => ({
    title,
    id: String(i),
    kind: ['approval', 'network', 'device', 'workflow'][i],
    detail: [
      '{"to":"jordan@example.org","subject":"Studio floor plan","file":"Studio plan.pdf"}',
      'Maya · Scout\nSaves a network rule for this agent.',
      'Only approve if your new phone shows 482 913.',
      'The outline is ready to review.',
    ][i],
    agentName: i === 2 || i === 1 ? undefined : agents[i].name,
    code: i === 2 ? '482 913' : undefined,
    actions:
      i === 1
        ? [
            { id: 'allow', label: 'Allow access' },
            { id: 'deny', label: 'Block access' },
          ]
        : [
            { id: 'approve', label: 'Approve', confirm: 'Approve this request?' },
            { id: 'reject', label: i === 3 ? 'Request changes' : 'Decline', reasonRequired: i === 3 },
          ],
  }));
  const messages = [
    { role: 'user', text: 'What do we still need to do before moving day?', time: time(5), id: '1' },
    {
      role: 'assistant',
      text: '**Friday is confirmed.** The movers arrive at 9 am.\n\n- Book the loading bay\n- Label the monitors\n- Send the floor plan to Jordan',
      time: time(4),
      id: '2',
      usage: { totalTokens: 782, promptTokens: 623, completionTokens: 159, elapsedMs: 2900 },
    },
    { role: 'user', text: 'Check the calendar for a walkthrough.', time: time(2), id: '3' },
    {
      role: 'assistant',
      id: '4',
      root: 'run',
      time: time(1),
      pending: running,
      reasoningLive: running,
      reasoning:
        'The walkthrough needs a free slot before Friday. I checked the shared calendar against the delivery window and found an opening on Thursday afternoon.',
      actions: [
        { id: 'a', label: 'Read studio calendar', status: 'completed', time: time(1) },
        { id: 'b', label: 'Check availability', status: running ? 'active' : 'completed', time: time(1) },
      ],
      text: running ? '' : 'Thursday at **3 pm** works for everyone. Shall I book 30 minutes?',
    },
  ];
  if (page === 'history') {
    const history = Array.from({ length: 8 }, (_, i) => ({
      ...messages[i % 2],
      id: 'old' + i,
      time: time(90 - i),
    }));
    messages.unshift(...history);
  }
  const empty = page === 'empty';
  let state = {
    status: review
      ? 'unpaired'
      : ['unpaired', 'confirm', 'revoked', 'pairing', 'offline', 'connecting'].includes(page)
      ? page
      : 'online',
    installation: page === 'connecting' ? undefined : 'Juniper Studio',
    user: page === 'connecting' ? undefined : 'Maya',
    pairingCode: '482 913',
    agents: agents.map(({ name, id, persona }) => ({ id, name, ...agentIdentity(persona) })),
    sessions: empty ? [] : sessions,
    decisions: empty ? [] : decisions,
    settings,
    admin: true,
    messages,
    attachments: [{ name: 'Studio plan.pdf', id: 'pdf' }],
    queue: running
      ? { throughOrder: 1, messages: [{ id: 'q', content: 'Draft a note to the team.' }] }
      : undefined,
  };
  const listeners = new Set();
  function update(patch) {
    state = { ...state, ...patch };
    listeners.forEach((f) => f());
  }
  let journal;
  if (page === 'stream') {
    // Synthetic frames arrive from the visual activity on a native worker.
    native.requestId = async () => 'visual-stream';
    native.watch = () => new Promise(() => {});
    native.stop = noop;
    journal = new Journal(sessions[0]);
    state.activeSessionId = sessions[0].id;
    state.attachments = [];
  }
  return {
    getSnapshot: () => state,
    subscribe: (f) => {
      listeners.add(f);
      journal?.follow(() => update({ messages: [...messages, ...journal.messages()] }), noop);
      return () => {
        journal?.stop();
        listeners.delete(f);
      };
    },
    refresh: noop,
    open: async (s) => update({ activeSessionId: s.id }),
    create: async (id) =>
      update({ activeSessionId: sessions.find((s) => s.agentId === id).id, messages: [], attachments: [] }),
    send: async (text) => {
      await new Promise((resolve) => setTimeout(resolve, 1700));
      update({ outgoing: [{ id: String(Date.now()), role: 'user', text, time: time(0), pending: true }] });
    },
    attach: async () => update({ queuedFiles: state.attachments }),
    removeFile: () => update({ queuedFiles: [] }),
    download: noop,
    stopRun: noop,
    removeQueued: async () => update({ queue: undefined }),
    decide: noop,
    revisions: async () => [
      { revision: 3, createdAt: '2026-12-18T08:40:00Z', changedSettingNames: ['Tone', 'History limit'] },
      { revision: 2, createdAt: '2026-12-17T02:12:00Z', changedSettingNames: ['Instructions'] },
      { revision: 1, createdAt: '2026-12-15T20:05:00Z', changedSettingNames: [] },
    ],
    changes: async (_, revision) =>
      revision === 3
        ? [
            { settingName: 'Tone', before: 'Neutral', after: 'Friendly' },
            { settingName: 'History limit', before: 5, after: 10 },
          ]
        : [{ settingName: 'Instructions', before: null, after: 'Help me plan my week.' }],
    openGroup: mockGroup,
    configure: noop,
    pair: async () => update({ status: 'confirm' }),
    confirm: async () => update({ status: 'online' }),
    disconnect: async () => update({ status: 'unpaired' }),
  };
}
function Visual() {
  const [scene, setScene] = React.useState(null);
  React.useEffect(() => {
    let revision = 0;
    const show = async (page) => {
      const id = ++revision;
      const rows = await editors({ role: 'admin', id: 'maya' }, agents);
      if (id === revision)
        setScene({
          id,
          client: fixture(
            page,
            rows.map((r) => r.item),
          ),
        });
    };
    const sub = DeviceEventEmitter.addListener('VisualPage', show);
    show('home');
    return () => sub.remove();
  }, []);
  return <SafeAreaProvider>{scene && <MobileApp key={scene.id} client={scene.client} />}</SafeAreaProvider>;
}
AppRegistry.registerComponent('KautukaVisual', () => Visual);
