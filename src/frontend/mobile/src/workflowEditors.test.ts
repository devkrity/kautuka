import { request } from './gateway';
import { workflowEditors } from './workflowEditors';

jest.mock('./gateway', () => ({ request: jest.fn(), enc: encodeURIComponent }));
jest.mock('./editors', () => ({ InputError: class extends Error {} }));

const me = { id: 'user', username: 'user', role: 'user' };
const helper = { id: 'a', name: 'Writer', enabled: true, modelId: 'm', scope: 'user', revision: 1 };
const workflow = {
  id: 'wf-1',
  ownerUserId: me.id,
  name: 'Brief',
  governed: true,
  revision: 8,
  inputSchema: { type: 'object', properties: { topic: { type: 'string' } }, required: ['topic'] },
  nodes: [
    { agentId: 'a', requiresReview: true, memoryWrites: false, sideEffects: 'none', outputKind: 'schema' },
  ],
};
const api = jest.mocked(request);
const rows = () => workflowEditors(me, [helper]);

beforeEach(() => {
  api.mockReset();
  api
    .mockResolvedValueOnce([workflow, { ...workflow, ownerUserId: 'other' }, { ...workflow, archived: true }])
    .mockResolvedValueOnce([{ workflowId: workflow.id, ownerUserId: me.id, status: 'waiting_for_review' }])
    .mockResolvedValueOnce([])
    .mockResolvedValueOnce(workflow);
});

it('lists only owned workflows and creates a reviewed step without launching it', async () => {
  const entries = await rows();
  expect(entries).toHaveLength(2);
  expect(entries[1]!.item.detail).toContain('waiting for review');
  await entries[0]!.save('create', { name: 'Brief', agent: 'a', task: 'Prepare a briefing' });
  expect(api).toHaveBeenLastCalledWith(
    '/api/workflows',
    expect.objectContaining({
      governed: true,
      nodes: [
        expect.objectContaining({
          requiresReview: true,
          sideEffects: 'none',
          memoryWrites: false,
          maxRetries: 0,
        }),
      ],
    }),
  );
});

it('starts a single reviewed run using only declared inputs', async () => {
  const editor = (await rows())[1]!;
  await expect(editor.save('run', {})).rejects.toThrow('topic');
  const input = { 'input:topic': 'Weather', 'input:extra': 'ignored' };
  await editor.save('run', input);
  expect(api).toHaveBeenLastCalledWith('/api/workflows/wf-1/instances', {
    expectedRevision: 8,
    input: { topic: 'Weather' },
    files: [],
  });
  await expect(editor.save('run', input)).rejects.toThrow('Refresh');
  expect(api).toHaveBeenCalledTimes(5);
});

it('creates weekday schedules with mandatory approval and inbox-only notices', async () => {
  const editor = (await rows())[1]!;
  await editor.save('schedule', { 'input:topic': 'Weather', frequency: 'weekdays', time: '08:05' });
  expect(api).toHaveBeenLastCalledWith('/api/autopilot/schedules', {
    expectedRevision: 8,
    targetType: 'workflow',
    targetId: 'wf-1',
    cronExpression: '5 8 * * 1-5',
    mode: 'needs_approval',
    schedulePromptContext: '{"topic":"Weather"}',
    workspaceFilePaths: [],
    notifyUiInbox: true,
    notifyChannels: false,
    preRunApprovalExpiryPolicy: 'next_occurrence',
    overlapPolicy: 'skip_and_notify',
  });
});

it('refuses a stale workflow or a replacement owned by another account', async () => {
  const editor = (await rows())[1]!;
  api
    .mockReset()
    .mockResolvedValueOnce({ ...workflow, revision: 9 })
    .mockResolvedValueOnce({ ...workflow, ownerUserId: 'other' });
  for (const action of ['run', 'schedule'])
    await expect(editor.save(action, { 'input:topic': 'Weather' })).rejects.toThrow('changed');
  expect(api.mock.calls.every((call) => call.length === 1)).toBe(true);
});

it('keeps complex or side-effecting workflows read-only', async () => {
  api
    .mockReset()
    .mockResolvedValueOnce([{ ...workflow, governed: false }])
    .mockResolvedValueOnce([])
    .mockResolvedValueOnce([]);
  expect((await rows())[1]!.item.options).toEqual([]);
});
