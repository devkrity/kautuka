import { memoryEditors } from './memoryEditors';
import { native } from './gateway';

jest.mock('./gateway', () => {
  const { NativeModules } = require('react-native');
  NativeModules.Kautuka = { request: jest.fn(), saveMemoryPreferences: jest.fn() };
  return jest.requireActual('./gateway');
});

const wire = jest.mocked(native);
const me = { id: 'owner', role: 'user', username: 'Sam' };
const agent = { id: 'helper', name: 'Diary', scope: 'user', modelId: 'm', revision: 1 };
const fact = {
  id: 'tea#1',
  title: 'Mint tea',
  content: 'Mint tea',
  category: 'food',
  updatedAt: '2026-12-12T06:00:00.1234567+10:00',
};
const copy = { ...fact, ownerUserId: me.id, targetType: 'user', id: 'copy/1' };
const personal = '/api/memories/personal';
const helper = '/api/memories/agents/helper';
const chat = {
  id: 'chat-1',
  name: 'Breakfast',
  agentId: 'helper',
  availability: 'available',
  updatedAt: fact.updatedAt,
  createdAt: fact.updatedAt,
  archived: false,
  resumable: true,
  activeRootRunId: null,
};
const history = { id: chat.id, targetType: 'agent', targetId: agent.id, originator: 'chat' };
const bundle = {
  facts: [fact],
  sessions: [history, { ...history, id: 'hidden' }],
  sharedSessionIds: [] as string[],
};
let reads: Record<string, unknown>;
beforeEach(() => {
  reads = {
    [personal]: [
      copy,
      { ...copy, id: 'foreign', ownerUserId: 'other' },
      { ...copy, id: 'bad', targetType: 'agent' },
    ],
    [helper]: bundle,
    [helper + '/preferences']: { usePersonal: true, share: false, consume: true },
    '/api/narad/v1/sessions?limit=200': { sessions: [chat], nextCursor: null },
  };
  wire.request.mockReset().mockImplementation(async (method, path) => {
    if (method !== 'GET') return { status: 204, body: '' };
    if (!(path in reads)) throw new Error('Unexpected read');
    return { status: 200, body: JSON.stringify(reads[path]) };
  });
});

it('edits only the signed-in personal copy with the displayed version, even without helpers', async () => {
  const result = await memoryEditors(me, []);
  expect(result).toHaveLength(1);
  const editor = result[0]!;
  expect(editor.item.group).toBe('Memory');
  await expect(editor.save('save', { content: '  ' })).rejects.toThrow('Enter the memory');
  expect(wire.request).toHaveBeenCalledTimes(1);
  await editor.save('save', { content: ' Green tea ' });
  expect(wire.request).toHaveBeenLastCalledWith(
    'PUT',
    personal + '/copy%2F1',
    JSON.stringify({
      title: 'Green tea',
      content: 'Green tea',
      category: 'food',
      updatedAt: fact.updatedAt,
    }),
  );
  expect(editor.item.options.find((option) => option.id === 'remove')?.confirm).toContain('earlier replies');
  await editor.save('remove', {});
  expect(wire.request).toHaveBeenLastCalledWith('DELETE', personal + '/copy%2F1', '');
});

it('copies the exact helper note revision and reports a conflict without retrying', async () => {
  const result = await memoryEditors(me, [agent]);
  const editor = result.find((entry) => entry.item.options[0]?.id === 'copy')!;
  expect(result.find((entry) => entry.item.id === 'preferences:helper')?.item.detail).toContain(
    'Share helper notes · Off',
  );
  wire.request.mockClear().mockResolvedValueOnce({ status: 409, body: 'private upstream details' });
  await expect(editor.save('copy', {})).rejects.toThrow('already copied');
  expect(wire.request).toHaveBeenCalledTimes(1);
  expect(wire.request).toHaveBeenCalledWith(
    'POST',
    helper + '/facts/tea%231/personal?updatedAt=' + encodeURIComponent(fact.updatedAt),
    '',
  );
});

it.each([true, false])('confirms an explicit chat-sharing change from shared=%s', async (shared) => {
  reads[helper] = { ...bundle, sharedSessionIds: shared ? [chat.id] : [] };
  const result = await memoryEditors(me, [agent]);
  const histories = result.filter((entry) => entry.item.id.startsWith('history:'));
  expect(histories).toHaveLength(1);
  const editor = histories[0]!;
  expect(editor.item.title).toContain(chat.name);
  expect(editor.item.options[0]?.confirm).toContain(shared ? 'Earlier replies' : 'past and future');
  await expect(editor.save(shared ? 'share' : 'revoke', {})).rejects.toThrow();
  await editor.save(shared ? 'revoke' : 'share', {});
  expect(wire.request).toHaveBeenLastCalledWith(
    'PUT',
    '/api/sessions/chat-1/history-sharing?shared=' + String(!shared),
    '',
  );
});

it.each([{ originator: 'channel' }, { archivedAt: fact.updatedAt }, { targetId: 'other' }])(
  'omits ineligible history %j',
  async (invalid) => {
    reads[helper] = { ...bundle, sessions: [{ ...history, ...invalid }] };
    const result = await memoryEditors(me, [agent]);
    expect(result.some((entry) => entry.item.id.startsWith('history:'))).toBe(false);
  },
);

it('loads only personal memories when the personal source is selected', async () => {
  const result = await memoryEditors(me, [agent], '');
  expect(result.map((row) => row.item.id)).toEqual(['personal:copy/1']);
  expect(wire.request.mock.calls.map(([, path]) => path)).toEqual([personal]);
});

it('queries only the selected helper and Narad without loading personal notes', async () => {
  const result = await memoryEditors(me, [agent, { ...agent, id: 'other' }], agent.id);
  expect(result.some((row) => row.item.id.startsWith('personal'))).toBe(false);
  expect(wire.request.mock.calls.map(([, path]) => path)).toEqual([
    '/api/narad/v1/sessions?limit=200',
    helper,
    helper + '/preferences',
  ]);
});

it('does not fall back to personal notes when a helper is no longer available', async () => {
  expect(await memoryEditors(me, [agent], 'other')).toEqual([]);
  expect(wire.request).not.toHaveBeenCalled();
});

it('pins the previous three permission flags and rejects stale saves', async () => {
  const [editor] = await memoryEditors(me, [agent], agent.id);
  wire.saveMemoryPreferences.mockResolvedValueOnce(412).mockResolvedValueOnce(204);
  const fields = { usePersonal: 'yes', share: 'yes', consume: 'no' };
  await expect(editor!.save('save', fields)).rejects.toThrow('changed');
  await editor!.save('save', fields);
  expect(wire.saveMemoryPreferences).toHaveBeenCalledWith(
    helper + '/preferences',
    '101',
    JSON.stringify({ usePersonal: true, share: true, consume: false }),
  );
});
