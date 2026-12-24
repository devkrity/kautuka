import React from 'react';
import { Alert, FlatList, useColorScheme, DeviceEventEmitter, NativeModules, StyleSheet } from 'react-native';
import { act, create, type ReactTestRenderer } from 'react-test-renderer';
import { SafeAreaView } from 'react-native-safe-area-context';
import type { MobileClient, Snapshot } from './client';
import { MobileApp } from './MobileApp';

jest.mock('react-native-safe-area-context', () => ({
  SafeAreaView: 'SafeAreaView',
}));

let tree: ReactTestRenderer;
let snapshot: Snapshot;
let notify: () => void;
const session = {
  id: '1',
  title: 'Trip',
  agentId: 'a',
  agentName: 'Planner',
  destinations: ['My Slack DM'],
};
const decision = {
  id: 'd',
  kind: 'network' as const,
  title: 'Request',
  detail: 'example.org',
  actions: [{ id: 'deny', label: 'Decline' }],
};
const settings = [
  {
    id: 'm',
    title: 'Model',
    detail: 'Select a model',
    options: [{ id: 'save', label: 'Save' }],
    fields: [
      {
        id: 'secret',
        type: 'secret' as const,
        label: 'API key',
        required: true,
      },
    ],
  },
];
const client: MobileClient = {
  getSnapshot: () => snapshot,
  subscribe: (listener) => {
    notify = listener;
    return () => {};
  },
  refresh: jest.fn(),
  loadOlder: jest.fn(),
  pair: jest.fn(),
  confirm: jest.fn(),
  disconnect: jest.fn(),
  send: jest.fn(),
  create: jest.fn(),
  decide: jest.fn(),
  revisions: jest.fn(),
  changes: jest.fn(),
  configure: jest.fn(),
  attach: jest.fn(),
  download: jest.fn(),
  open: jest.fn(async (current) => update({ activeSessionId: current.id })),
};

function update(part: Partial<Snapshot>) {
  snapshot = { ...snapshot, ...part };
  notify();
}

beforeEach(async () => {
  jest.clearAllMocks();
  NativeModules.Kautuka = {
    invitationReview: jest.fn().mockResolvedValue(null),
    dismissInvitation: jest.fn(),
    rememberAsk: jest.fn(),
  };
  snapshot = {
    status: 'unpaired',
    agents: [],
    decisions: [],
    messages: [],
    sessions: [],
    settings: [],
  };
  await act(async () => {
    tree = create(<MobileApp client={client} />);
  });
});
afterEach(() => {
  act(() => tree.unmount());
  jest.restoreAllMocks();
  jest.mocked(useColorScheme).mockReturnValue('light');
});

const visibleText = () =>
  tree.root
    .findAll(() => true)
    .flatMap((node) => node.children.filter((child) => typeof child === 'string'))
    .join(' ');
const field = (label: string) => tree.root.findAllByProps({ accessibilityLabel: label })[0]!.props;
const tap = (label: string) => act(async () => field(label).onPress());
const set = (label: string, value: string) => act(() => field(label).onChangeText(value));
const show = (patch: Partial<Snapshot>) => act(() => update(patch));

it('keeps shared text local until the user chooses an agent and sends', async () => {
  NativeModules.Kautuka.takeAsk = jest
    .fn()
    .mockResolvedValueOnce({ text: 'Review this draft', pairing: 'phone' });
  jest.mocked(client.create).mockImplementationOnce(async () => update({ activeSessionId: session.id }));
  await act(async () =>
    update({ status: 'online', agents: [{ id: session.agentId, name: 'Planner' }], sessions: [session] }),
  );
  expect(visibleText()).toContain('Choose agent and chat');
  expect(client.create).not.toHaveBeenCalled();
  await tap('New chat with Planner');
  expect(NativeModules.Kautuka.rememberAsk).toHaveBeenCalledWith('phone', 'a', '1');
  expect(field('Message').value).toBe('Review this draft');
  expect(client.send).not.toHaveBeenCalled();
});

it('offers the last Ask destination first, preserving an unsent draft and its active stream', async () => {
  const phone = NativeModules.Kautuka;
  phone.takeAsk = jest.fn().mockResolvedValueOnce(null);
  await act(async () =>
    update({ status: 'online', agents: [{ id: 'a', name: 'Planner' }], sessions: [session] }),
  );
  await tap('Open Trip');
  set('Message', 'My notes');
  phone.takeAsk.mockResolvedValueOnce({ pairing: 'phone', agent: 'a', session: '1', text: 'From Chrome' });
  await act(async () => {
    DeviceEventEmitter.emit('KautukaAsk', null);
  });
  expect(visibleText()).toContain('Continue with Planner');
  expect(visibleText()).toContain('Trip · My Slack DM');
  expect(phone.rememberAsk).not.toHaveBeenCalled();
  await tap('Continue with Planner');
  expect(field('Message').value).toBe('My notes\n\nFrom Chrome');
  expect(client.open).toHaveBeenCalledTimes(1);
  expect(client.create).not.toHaveBeenCalled();
  expect(client.send).not.toHaveBeenCalled();
});
it('hides stale Ask choices and lets a user select another existing chat', async () => {
  const phone = NativeModules.Kautuka;
  phone.takeAsk = jest.fn().mockResolvedValueOnce({ pairing: 'phone', agent: 'a', session: 'old', text: '' });
  await act(async () =>
    update({
      status: 'online',
      agents: [{ id: 'a', name: 'Planner' }],
      sessions: [session, { ...session, id: 'old', title: 'Archived', resumable: false }],
    }),
  );
  expect(visibleText()).not.toContain('Continue with Planner');
  await tap('Choose another agent or chat');
  await tap('Planner chats');
  expect(field('Open Archived').disabled).toBe(true);
  await tap('Back to agents');
  await tap('Planner chats');
  await tap('Open Trip');
  expect(phone.rememberAsk).toHaveBeenCalledWith('phone', 'a', '1');
  expect(client.open).toHaveBeenCalledWith(session);
  expect(client.create).not.toHaveBeenCalled();
  expect(client.send).not.toHaveBeenCalled();
});

it('routes shared text through Chats without attaching it after cancellation', async () => {
  const phone = NativeModules.Kautuka;
  phone.takeAsk = jest.fn().mockResolvedValueOnce({ pairing: 'phone', text: 'Private draft' });
  await act(async () =>
    update({ status: 'online', agents: [{ id: 'a', name: 'Planner' }], sessions: [session] }),
  );
  await tap('Choose another agent or chat');
  await tap('Planner chats');
  await tap('Cancel Ask Kautuka');
  await tap('Open Trip');
  expect(field('Message').value).toBe('');
  expect(phone.rememberAsk).not.toHaveBeenCalled();
});
it('shows a reconnecting screen without invitation controls while restoring', () => {
  show({ status: 'connecting' });
  expect(visibleText()).toContain('Reconnecting…');
  expect(tree.root.findAllByProps({ accessibilityLabel: 'Scan QR code' })).toHaveLength(0);
  show({ status: 'unpaired' });
  expect(field('Scan QR code')).toBeDefined();
});
it('follows appearance changes and stores the chosen phone theme', async () => {
  const appearance = jest.mocked(useColorScheme).mockReturnValue('light');
  const phone = NativeModules.Kautuka;
  let theme = 'System';
  phone.privacySettings = jest.fn(async () => ({ theme, lock: false, alerts: false }));
  phone.choose = jest.fn(async () => 2);
  phone.setTheme = jest.fn(async (value: string) => {
    theme = value;
    appearance.mockReturnValue('dark');
  });
  show({ status: 'online', user: 'Owner' });
  await tap('More');
  const paper = () => StyleSheet.flatten(tree.root.findByType(SafeAreaView).props.style).backgroundColor;
  expect(paper()).toBe('#F7F8FB');
  await tap('Theme');
  expect(phone.choose).toHaveBeenCalledWith('Theme', ['System', 'Light', 'Dark'], 0);
  expect(phone.setTheme).toHaveBeenCalledWith('Dark');
  show({ agents: [] });
  expect(paper()).toBe('#10141C');
  expect(visibleText()).toContain('Dark');
});

const review = {
  handle: 'review:private',
  peer: '100.71.42.3',
  ownerSignIn: true,
  remainingMs: 300000,
};
it('shows a cold-start invitation without connecting until the recipient confirms', async () => {
  // Native retains this reference through initial restore until dismissed or consumed.
  NativeModules.Kautuka.invitationReview.mockResolvedValue(review);
  await act(async () => {
    tree.unmount();
    tree = create(<MobileApp client={client} />);
  });
  expect(visibleText()).toContain(review.peer);
  expect(visibleText()).toContain('own the network');
  expect(visibleText()).not.toContain(review.handle);
  expect(client.pair).not.toHaveBeenCalled();
  NativeModules.Kautuka.invitationReview.mockResolvedValue(null);
  await tap('Connect this phone');
  expect(client.pair).toHaveBeenCalledWith(review.handle);
  expect(client.confirm).not.toHaveBeenCalled();
});

it('ignores replacement events and preserves typed input when a warm invitation is dismissed', async () => {
  await tap('Paste invitation');
  set('Invitation', 'private text');
  NativeModules.Kautuka.invitationReview.mockResolvedValueOnce({
    ...review,
    ownerSignIn: false,
  });
  await act(async () => {
    DeviceEventEmitter.emit('KautukaInvitation');
  });
  expect(visibleText()).toContain('private network');
  const count = NativeModules.Kautuka.invitationReview.mock.calls.length;
  await act(async () => {
    DeviceEventEmitter.emit('KautukaInvitation', { handle: 'replacement' });
  });
  expect(NativeModules.Kautuka.invitationReview).toHaveBeenCalledTimes(count);
  await tap('Dismiss invitation');
  expect(NativeModules.Kautuka.dismissInvitation).toHaveBeenCalledWith(review.handle);
  expect(field('Invitation').value).toBe('private text');
  set('Invitation', review.handle);
  await tap('Continue');
  expect(client.pair).not.toHaveBeenCalled();
});

it('discards an expired invitation without connecting', async () => {
  jest.useFakeTimers();
  try {
    NativeModules.Kautuka.invitationReview.mockResolvedValueOnce(review);
    await act(async () => {
      DeviceEventEmitter.emit('KautukaInvitation');
    });
    expect(visibleText()).toContain(review.peer);
    await act(async () => {
      jest.advanceTimersByTime(review.remainingMs);
    });
    expect(visibleText()).not.toContain(review.peer);
    expect(NativeModules.Kautuka.dismissInvitation).toHaveBeenCalledWith(review.handle);
    expect(client.pair).not.toHaveBeenCalled();
  } finally {
    jest.useRealTimers();
  }
});

it('keeps an existing number check safe from incoming links', async () => {
  show({ status: 'confirm', pairingCode: '432198' });
  NativeModules.Kautuka.invitationReview.mockClear();
  await act(async () => {
    DeviceEventEmitter.emit('KautukaInvitation');
  });
  expect(NativeModules.Kautuka.invitationReview).not.toHaveBeenCalled();
  expect(visibleText()).toContain('432198');
  expect(client.pair).not.toHaveBeenCalled();
});

it('submits an invitation only after entry, then requires an independent code check', async () => {
  await tap('Paste invitation');
  expect(field('Continue').disabled).toBe(true);
  set('Invitation', '  invite  ');
  await tap('Continue');
  expect(client.pair).toHaveBeenCalledWith('invite');
  show({ status: 'confirm', pairingCode: '432198' });
  expect(client.confirm).not.toHaveBeenCalled();
  expect(visibleText()).toContain('432198');
  await tap('I approved this phone');
  expect(client.confirm).toHaveBeenCalledTimes(1);
});

it('accepts a scan and never logs a scanner exception in the screen', async () => {
  NativeModules.Kautuka = {
    scanInvitation: jest.fn().mockRejectedValueOnce(new Error('secret-key')).mockResolvedValue('qr-code'),
  };
  await tap('Scan QR code');
  expect(client.pair).not.toHaveBeenCalled();
  expect(visibleText()).not.toContain('secret-key');
  await tap('Scan QR code');
  expect(client.pair).toHaveBeenCalledWith('qr-code');
});

it('pages older messages at the inverted list footer without scrolling away from the current turn', async () => {
  const latest = { id: 'latest', role: 'assistant' as const, text: 'Recent reply' };
  const older = { id: 'older', role: 'user' as const, text: 'Earlier question' };
  show({ status: 'online', sessions: [session], messages: [latest] });
  await tap('Chats');
  await tap('Planner chats');
  await tap('Open Trip');
  expect(visibleText()).not.toContain('Load older messages');
  show({ hasOlder: true });
  const list = tree.root.findByType(FlatList);
  expect(list.props.inverted).toBe(true);
  expect(list.props.ListFooterComponent).toBeTruthy();
  expect(list.props.maintainVisibleContentPosition.minIndexForVisible).toBe(0);
  const scroll = jest.spyOn(list.instance, 'scrollToOffset');
  const savedPress = field('Load older messages').onPress;
  show({ status: 'offline' });
  expect(field('Load older messages').disabled).toBe(true);
  await act(async () => savedPress());
  expect(client.loadOlder).not.toHaveBeenCalled();
  show({ status: 'online' });
  let finish!: () => void;
  jest.mocked(client.loadOlder!).mockImplementationOnce(
    () =>
      new Promise<void>((resolve) => {
        finish = () => {
          update({ messages: [older, latest], hasOlder: false });
          resolve();
        };
      }),
  );
  await tap('Load older messages');
  expect(field('Loading older messages…').disabled).toBe(true);
  await act(async () => finish());
  expect(client.loadOlder).toHaveBeenCalledTimes(1);
  expect(list.props.data).toEqual([latest, older]);
  expect(visibleText()).not.toContain('Load older messages');
  expect(scroll).not.toHaveBeenCalled();
});

it('opens the selected conversation, discloses mirroring, sends and disables stale writes', async () => {
  show({
    status: 'online',
    sessions: [session],
    attachments: [{ id: 'x', name: 'receipt.pdf' }],
  });
  await tap('Chats');
  await tap('Planner chats');
  await tap('Open Trip');
  expect(client.open).toHaveBeenCalledWith(session);
  expect(visibleText()).toContain('My Slack DM');
  await tap('Attach file');
  expect(client.attach).toHaveBeenCalledTimes(1);
  await tap('receipt.pdf');
  expect(client.download).toHaveBeenCalledWith('x');
  set('Message', 'Hello');
  await tap('Send message');
  expect(client.send).toHaveBeenCalledWith('Hello');
  const text = '## Summary\n\n**Ready**\n\n```js\nfoo()\n```';
  NativeModules.Kautuka.copyText = jest.fn();
  show({
    sessions: [{ ...session, activeRootRunId: 'run' }],
    messages: [
      {
        id: 'reply',
        role: 'assistant',
        text,
        time: '2026-12-18T00:00:00Z',
        stage: 'Working…',
        reasoning: 'The calendar is free on Tuesday.',
        actions: [{ id: '1', label: 'Reading document', status: 'active' }],
        usage: { promptTokens: 23, completionTokens: 13, totalTokens: 36 },
      },
    ],
    queue: { messages: [{ id: 'q', content: 'Waiting' }], throughOrder: 1 },
  });
  expect(visibleText()).toContain('Summary');
  expect(field('Reasoning').accessibilityState.expanded).toBe(false);
  await tap('Reasoning');
  expect(field('Reasoning').accessibilityState.expanded).toBe(true);
  expect(visibleText()).toContain('The calendar is free on Tuesday.');
  await tap('1 queued');
  expect(visibleText()).toContain('Waiting');
  await tap('Copy response');
  await tap('Copy code');
  expect(NativeModules.Kautuka.copyText.mock.calls).toEqual([[text], ['foo()']]);
  expect(visibleText()).toContain('Reading document');
  expect(visibleText()).toContain('36 tokens');
  expect(visibleText()).not.toContain('Copy response');
  let finish!: () => void;
  jest.mocked(client.send).mockImplementationOnce(
    () =>
      new Promise((resolve) => {
        finish = resolve;
      }),
  );
  set('Message', 'Next');
  await tap('Send message');
  expect(visibleText()).toContain('Sending…');
  await act(async () => finish());
  expect(visibleText()).not.toContain('Sending…');
  set('Message', 'Unsent draft');
  show({ status: 'offline' });
  expect(field('Send message').disabled).toBe(true);
  show({ status: 'revoked' });
  expect(visibleText()).not.toContain('Unsent draft');
});

it('keeps original approval inputs accessible and never merges duplicate fields', async () => {
  const detail = '{"to":"jordan@example.org","file":"Plan.pdf"}';
  show({ status: 'online', decisions: [{ ...decision, kind: 'approval', detail }] });
  await tap('Inbox');
  expect(visibleText()).toContain('Plan.pdf');
  await tap('Show original');
  expect(visibleText()).toContain(detail);
  await tap('Show fields');
  const duplicate = '{"to":"first","to":"second"}';
  show({ decisions: [{ ...decision, kind: 'approval', detail: duplicate }] });
  expect(visibleText()).toContain(duplicate);
  expect(visibleText()).not.toContain('Show original');
});

it('applies only actions offered by the server and removes resolved requests', async () => {
  show({ status: 'online', decisions: [decision] });
  await tap('Inbox');
  show({ status: 'offline' });
  expect(field('Decline').disabled).toBe(true);
  show({ status: 'online' });
  await tap('Decline');
  expect(client.decide).toHaveBeenCalledWith(decision, 'deny', undefined);
  show({ decisions: [] });
  expect(visibleText()).not.toContain('example.org');
});

it('keeps only the newest provider list and allows manual entry after failure', async () => {
  const gateway = require('./gateway') as typeof import('./gateway');
  let finish!: (value: unknown) => void;
  const lookup = jest.spyOn(gateway, 'request')
    .mockImplementationOnce(() => new Promise((resolve) => { finish = resolve; }))
    .mockResolvedValueOnce({ models: [{ id: 'qwen4:35b-a3b-q4_K_M' }] })
    .mockRejectedValueOnce(new Error('offline'));
  NativeModules.Kautuka.choose = jest.fn()
    .mockResolvedValueOnce(0).mockResolvedValueOnce(1).mockResolvedValueOnce(0).mockResolvedValueOnce(0);
  show({ status: 'online', settings: [{
    ...settings[0]!,
    fields: [
      { id: 'provider', label: 'Provider', choices: [{ id: 'a', label: 'A' }, { id: 'b', label: 'B' }] },
      { id: 'name', label: 'Exact ID' },
      { id: 'reasoning', label: 'Reasoning', reasoning: {} },
    ],
  }] });
  await tap('More');
  await tap('Show options');
  await tap('Provider');
  await tap('Provider');
  await act(async () => finish({ models: [{ id: 'stale' }] }));
  await tap('Choose from provider');
  expect(field('Exact ID').value).toBe('qwen4:35b-a3b-q4_K_M');
  await tap('Provider');
  expect(lookup).toHaveBeenCalledWith('/api/settings/models/discover', { providerId: 'b' });
  expect(field('Exact ID').value).toBe('');
  expect(visibleText()).toContain('Enter the ID manually');
  set('Exact ID', 'manual:tag');
  expect(field('Exact ID').value).toBe('manual:tag');
});

it('masks credentials, requires confirmation and forgets the value after a successful save', async () => {
  const alert = jest.spyOn(Alert, 'alert').mockImplementation(() => {});
  show({ status: 'online', settings });
  await tap('More');
  await tap('Show options');
  expect(field('API key').secureTextEntry).toBe(true);
  expect(field('Save').disabled).toBe(true);
  set('API key', 'private-value');
  await tap('Save');
  expect(client.configure).not.toHaveBeenCalled();
  await act(async () => alert.mock.calls[0]![2]![1]!.onPress!());
  expect(client.configure).toHaveBeenCalledWith(settings[0], 'save', {
    secret: 'private-value',
  });
  await tap('Show options');
  expect(field('API key').value).toBe('');
});

it('prioritizes recent chats and opens settings categories as separate screens', async () => {
  const saved = { ...settings[0]!, group: 'Models' };
  show({ status: 'online', sessions: [session], settings: [saved], decisions: [] });
  expect(visibleText()).toContain('Recent chats');
  expect(visibleText()).not.toContain('Nothing waiting');
  await tap('Open Trip');
  await tap('Back to chats');
  expect(visibleText()).toContain('Recent chats');
  show({ decisions: [decision] });
  await tap('Review requests');
  expect(visibleText()).toContain('example.org');
  await tap('More');
  await tap('Models');
  expect(visibleText()).toContain('Select a model');
  expect(visibleText()).not.toContain('Connected account');
  await tap('Back to More');
  expect(visibleText()).toContain('Connected account');
});
it('preserves the current search and draft across the conversation back action', async () => {
  show({ status: 'online', sessions: [session], agents: [{ id: 'a', name: 'Planner' }] });
  await tap('Chats');
  await tap('Planner chats');
  set('Search conversations', 'trip');
  await tap('Open Trip');
  set('Message', 'Pick up here');
  await tap('Back to chats');
  expect(field('Search conversations').value).toBe('trip');
  expect(visibleText()).toContain('Draft');
  await tap('Open Trip');
  expect(field('Message').value).toBe('Pick up here');
});
it('shows only agents first and remembers an open thread across tabs without reopening it', async () => {
  const agents = [
    { id: 'a', name: 'Planner' },
    { id: 'b', name: 'Research' },
  ];
  const sessions = [session, { ...session, id: '2', title: 'Notes', agentId: 'b', agentName: 'Research' }];
  show({ status: 'online', agents, sessions });
  await tap('Chats');
  expect(visibleText()).not.toContain('Trip');
  expect(visibleText()).not.toContain('Notes');
  await tap('Planner chats');
  expect(visibleText()).toContain('Trip');
  expect(visibleText()).not.toContain('Notes');
  await tap('Open Trip');
  set('Message', 'Unsent');
  await tap('Inbox');
  show({ sessions: [...sessions].reverse() });
  await tap('Chats');
  expect(field('Message').value).toBe('Unsent');
  expect(client.open).toHaveBeenCalledTimes(1);
  await tap('Back to chats');
  await tap('Home');
  await tap('Chats');
  expect(visibleText()).toContain('Trip');
  await tap('Back to agents');
  await tap('Research chats');
  expect(visibleText()).toContain('Notes');
  expect(visibleText()).not.toContain('Trip');
  await tap('New chat');
  expect(client.create).toHaveBeenCalledWith('b');
});
it('opens only the selected editable agent and retains changes across sections', async () => {
  const agents = [
    { id: 'a', name: 'Planner' },
    { id: 'b', name: 'Other' },
  ];
  const item = {
    id: 'agent-a',
    title: 'Planner',
    detail: 'Model',
    group: 'Agents',
    agent: { id: 'a', revision: 1, skills: ['Calendar'], connectors: [], persona: true },
    fields: [
      { id: 'name', label: 'Name', value: 'Planner' },
      { id: 'tone', label: 'Tone', section: 'Persona' as const, value: 'Friendly' },
    ],
    options: [{ id: 'save', label: 'Save changes' }],
  };
  show({ status: 'online', agents, sessions: [session], settings: [item] });
  await tap('Chats');
  expect(tree.root.findAllByProps({ accessibilityLabel: 'Settings for Other' })).toHaveLength(0);
  await tap('Planner chats');
  await tap('Settings for Planner');
  set('Name', 'Planner 2');
  await tap('Persona');
  expect(field('Tone').value).toBe('Friendly');
  await tap('Skills');
  expect(visibleText()).toContain('Calendar');
  await tap('Main');
  expect(field('Name').value).toBe('Planner 2');
  const alert = jest.spyOn(Alert, 'alert').mockImplementation(() => {});
  await tap('Save changes');
  await act(async () => alert.mock.calls[0]![2]![1]!.onPress!());
  expect(client.configure).toHaveBeenCalledWith(item, 'save', { name: 'Planner 2' });
  await tap('Back to chats');
  expect(visibleText()).toContain('Trip');
});

it('shows Roller under Agent Tools and confirms a change from Ask first to Trusted', async () => {
  const item = {
    id: 'agent-a',
    title: 'My Assistant',
    detail: 'Model',
    group: 'Agents',
    agent: { id: 'a', revision: 1, skills: [], connectors: [], persona: true },
    fields: [
      {
        id: 'agentTool:roller',
        section: 'Connectors' as const,
        label: 'Roller',
        agentTool: { id: 'roller', revision: 1, unavailable: false },
        value: 'ask',
        choices: [
          { id: 'ask', label: 'Ask first' },
          { id: 'on', label: 'Trusted' },
        ],
      },
    ],
    options: [{ id: 'save', label: 'Save changes', confirm: 'Update My Assistant?' }],
  };
  show({
    status: 'online',
    agents: [{ id: 'a', name: 'My Assistant' }],
    sessions: [session],
    settings: [item],
  });
  await tap('Chats');
  await tap('My Assistant chats');
  await tap('Settings for My Assistant');
  await tap('Connectors');
  expect(visibleText()).toContain('Agent Tools');
  expect(field('Roller · Ask first').accessibilityState.checked).toBe(true);
  await tap('Roller · Trusted');
  const alert = jest.spyOn(Alert, 'alert').mockImplementation(() => {});
  await tap('Save changes');
  expect(alert.mock.calls[0]![1]).toContain('Roller · Trusted');
  expect(client.configure).not.toHaveBeenCalled();
  await act(async () => alert.mock.calls[0]![2]![1]!.onPress!());
  expect(client.configure).toHaveBeenCalledWith(item, 'save', { 'agentTool:roller': 'on' });
});

it('keeps advanced settings folded and discards an unfinished bot token when leaving Channels', async () => {
  show({
    status: 'online',
    agents: [{ id: 'a', name: 'My Assistant' }],
    sessions: [session],
    settings: [
      {
        id: 'agent-a',
        title: 'My Assistant',
        detail: 'Model',
        group: 'Agents',
        agent: {
          id: 'a',
          revision: 1,
          skills: [],
          connectors: [],
          persona: true,
          channels: { telegram: true, separate: false, slack: true },
        },
        fields: [{ id: 'timeout', section: 'Runtime', label: 'Run duration', value: '120' }],
        options: [{ id: 'connector:calendar', label: 'Allow Calendar', confirm: 'Add Calendar?' }],
      },
    ],
  });
  await tap('Chats');
  await tap('My Assistant chats');
  await tap('Settings for My Assistant');
  await tap('Runtime');
  expect(visibleText()).not.toContain('Run duration');
  await tap('Advanced limits');
  expect(visibleText()).toContain('Run duration');
  await tap('Connectors');
  expect(visibleText()).not.toContain('Calendar');
  await tap('Manage connectors');
  expect(visibleText()).toContain('Calendar');
  await tap('Channels');
  expect(visibleText()).toContain('Account bot configured');
  await tap('Set up separate bot');
  expect(field('Telegram bot token').secureTextEntry).toBe(true);
  set('Telegram bot token', 'test-only');
  await tap('Main');
  await tap('Channels');
  await tap('Set up separate bot');
  expect(field('Telegram bot token').value).toBe('');
  expect(client.configure).not.toHaveBeenCalled();
});

it('loads history on demand and confirms a named personal copy', async () => {
  const item = {
    id: 'agent-a',
    title: 'My Assistant',
    detail: 'Model',
    group: 'Agents',
    agent: { id: 'a', revision: 2, skills: [], connectors: [], persona: true },
    options: [{ id: 'duplicate', label: 'Duplicate agent' }],
  };
  jest
    .mocked(client.revisions)
    .mockResolvedValue([{ revision: 2, createdAt: '2026-12-01T00:00:00Z', changedSettingNames: ['Tone'] }]);
  jest
    .mocked(client.changes)
    .mockResolvedValue([{ settingName: 'Tone', before: 'Neutral', after: 'Friendly' }]);
  show({ status: 'online', agents: [{ id: 'a', name: item.title }], sessions: [session], settings: [item] });
  await tap('Chats');
  await tap('My Assistant chats');
  await tap('Settings for My Assistant');
  expect(client.revisions).not.toHaveBeenCalled();
  await tap('Revision history');
  expect(client.changes).not.toHaveBeenCalled();
  await tap('Revision 2');
  expect(visibleText()).toContain('Friendly');
  await tap('Duplicate agent');
  expect(visibleText()).not.toContain('Friendly');
  set('Copy name', 'Helper');
  const alert = jest.spyOn(Alert, 'alert').mockImplementation(() => {});
  await tap('Create copy');
  expect(client.configure).not.toHaveBeenCalled();
  await act(async () => alert.mock.calls[0]![2]![1]!.onPress!());
  expect(client.configure).toHaveBeenCalledWith(item, 'duplicate', { copyName: 'Helper' });
});

it('loads workflows on demand and keeps scheduling separate from running now', async () => {
  const openGroup = jest.fn().mockResolvedValue([
    {
      id: 'workflow:a',
      title: 'Brief',
      detail: 'Latest run',
      group: 'Workflows',
      fields: [{ id: 'time', label: 'Time', value: '09:00' }],
      options: [
        { id: 'run', label: 'Run now' },
        { id: 'schedule', label: 'Add schedule' },
      ],
    },
  ]);
  client.openGroup = openGroup;
  try {
    show({ status: 'online', user: 'Owner' });
    await tap('More');
    expect(openGroup).not.toHaveBeenCalled();
    await tap('Workflows');
    expect(openGroup).toHaveBeenCalledWith('Workflows', '');
    await tap('Show options');
    expect(visibleText()).toContain('Run now');
    expect(visibleText()).not.toContain('Add schedule');
    await tap('Schedule');
    expect(visibleText()).not.toContain('Run now');
    expect(visibleText()).toContain('Add schedule');
  } finally {
    delete client.openGroup;
  }
});
