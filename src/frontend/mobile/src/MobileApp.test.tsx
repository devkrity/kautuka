import React from 'react';
import { Alert, NativeModules } from 'react-native';
import { act, create, type ReactTestRenderer } from 'react-test-renderer';
import type { MobileClient, Snapshot } from './client';
import { MobileApp } from './MobileApp';

jest.mock('react-native-safe-area-context', () => ({ SafeAreaView: 'SafeAreaView' }));

let tree: ReactTestRenderer;
let snapshot: Snapshot;
let notify: () => void;
const session = { id: '1', title: 'Trip', agentId: 'a', agentName: 'Planner', destinations: ['My Slack DM'] };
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
    fields: [{ id: 'secret', type: 'secret' as const, label: 'API key', required: true }],
  },
];
const client: MobileClient = {
  getSnapshot: () => snapshot,
  subscribe: (listener) => {
    notify = listener;
    return () => {};
  },
  refresh: jest.fn(),
  pair: jest.fn(),
  confirm: jest.fn(),
  disconnect: jest.fn(),
  send: jest.fn(),
  create: jest.fn(),
  decide: jest.fn(),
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
  snapshot = { status: 'unpaired', agents: [], decisions: [], messages: [], sessions: [], settings: [] };
  await act(async () => {
    tree = create(<MobileApp client={client} />);
  });
});
afterEach(() => {
  act(() => tree.unmount());
  jest.restoreAllMocks();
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

it('opens the selected conversation, discloses mirroring, sends and disables stale writes', async () => {
  show({ status: 'online', sessions: [session], attachments: [{ id: 'x', name: 'receipt.pdf' }] });
  await tap('Chats');
  const row = tree.root.findAll(
    (node) =>
      node.props.accessibilityRole === 'button' && !!node.props.onPress && !node.props.accessibilityLabel,
  )[0]!;
  await act(async () => row.props.onPress());
  expect(client.open).toHaveBeenCalledWith(session);
  expect(visibleText()).toContain('My Slack DM');
  await tap('Attach file');
  expect(client.attach).toHaveBeenCalledTimes(1);
  await tap('receipt.pdf');
  expect(client.download).toHaveBeenCalledWith('x');
  set('Message', 'Hello');
  await tap('Send message');
  expect(client.send).toHaveBeenCalledWith('Hello');
  set('Message', 'Unsent draft');
  show({ status: 'offline' });
  expect(field('Send message').disabled).toBe(true);
  show({ status: 'revoked' });
  expect(visibleText()).not.toContain('Unsent draft');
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
  expect(client.configure).toHaveBeenCalledWith(settings[0], 'save', { secret: 'private-value' });
  await tap('Show options');
  expect(field('API key').value).toBe('');
});
