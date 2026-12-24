import { AppState, DeviceEventEmitter } from 'react-native';
import { mobileClient } from './adapter';
import { editors, providerModels } from './editors';
import { native } from './gateway';

jest.mock('./gateway', () => {
  const { NativeModules } = require('react-native');
  NativeModules.Kautuka = {
    background: jest.fn(),
    privacySettings: jest.fn(),
    notifyEvent: jest.fn(),
    restore: jest.fn(),
    upload: jest.fn(),
    download: jest.fn(),
    pendingCode: jest.fn(),
    rememberAsk: jest.fn(),
    watch: jest.fn(),
    stop: jest.fn(),
    request: jest.fn(),
    pair: jest.fn(),
    disconnect: jest.fn(),
    requestId: jest.fn(),
    turnId: jest.fn(async (_owner, _agent, _session, id) => 'turn-' + id),
  };
  return jest.requireActual('./gateway');
});

const wire = jest.mocked(native);
const record = {
  id: 'session-1',
  name: 'First chat',
  createdAt: '2026-08-04T00:00:00Z',
  archived: false,
  activeRootRunId: null,
  resumable: true,
  kautukaMirrors: ['Slack'],
  agentId: 'helper',
  availability: 'available',
  updatedAt: '2026-08-05T00:00:00Z',
};
const me = {
  id: 'owner',
  username: 'Sam',
  role: 'user',
  canImportConnectors: true,
};
const agent = {
  id: 'helper',
  name: 'Assistant',
  enabled: true,
  modelId: 'model',
  systemPrompt: 'Existing instructions',
  scope: 'user',
  ownerUserId: me.id,
  revision: 3,
  mcpBindings: [],
  approvalConfig: { timeoutSeconds: 100 },
};
const invited = {
  id: 'phone',
  label: 'Android',
  code: '432876',
  userId: 'owner',
  status: 'pending',
};
const pending = {
  id: 'example',
  userId: me.id,
  agentId: 'helper',
  destination: 'example.org',
  status: 'pending',
  port: 443,
  ownerCanApproveOwn: true,
};
const authority = (seq: number) => ({
  type: 'message.user.recorded',
  protocolVersion: 'narad/v1',
  eventId: 'event-' + seq,
  timestamp: '2026-08-05T00:00:00Z',
  sessionId: record.id,
  sessionSequence: seq,
  messageId: 'msg-' + seq,
  messageScope: 'run',
  content: 'Message ' + seq,
});
const response = (data: unknown, status = 200) => ({
  status,
  body: JSON.stringify(data),
});
let client: ReturnType<typeof mobileClient>;
let unsubscribe: () => void;
let overrides: Record<string, ReturnType<typeof response>>;
let counter = 0;
beforeEach(() => {
  jest.clearAllMocks();
  wire.restore.mockResolvedValue(true);
  wire.requestId.mockImplementation(async () => 'id-' + ++counter);
  wire.watch.mockImplementation(() => new Promise<void>(() => {}));
  overrides = {
    '/api/auth/me': response(me),
    '/api/settings/agents': response({ agents: [agent] }),
    '/api/narad/v1/sessions?limit=200': response({
      sessions: [record],
      nextCursor: null,
    }),
    '/api/approvals/pending': response([]),
    '/api/network-access/requests': response({
      revision: 17,
      requests: [pending],
    }),
    '/api/remote/devices': response({
      devices: [invited, { ...invited, userId: 'other', id: 'other-phone' }],
    }),
    '/api/connectors': response({ connectors: [] }),
    '/api/settings/models': response({
      models: [{ id: 'model', providerId: 'provider', modelName: 'Model' }],
    }),
    '/api/narad/v1/sessions/session-1/events?agentId=helper&limit=500&afterSessionSequence=0': response({
      events: [authority(1)],
      nextSessionSequence: null,
    }),
    '/api/sessions/session-1/assets': response({ assets: [] }),
  };
  wire.request.mockImplementation(
    async (method, path) =>
      overrides[path] ?? (method === 'GET' ? response({}, 404) : response({ status: 'accepted' })),
  );
  client = mobileClient();
  unsubscribe = client.subscribe(() => {});
});
afterEach(() => {
  unsubscribe();
  jest.restoreAllMocks();
});

async function backgroundChecks(enabled = false) {
  unsubscribe();
  wire.privacySettings.mockResolvedValue({ alerts: true, connectionAlerts: enabled });
  const listener = jest.spyOn(AppState, 'addEventListener');
  unsubscribe = client.subscribe(() => {});
  await client.refresh();
  const onState = listener.mock.calls[0]![1] as (value: string) => void;
  onState('background');
  await Promise.resolve();
  const clock = jest.spyOn(Date, 'now');
  return async (...times: number[]) => {
    for (const seconds of times) {
      clock.mockReturnValue(100000 + seconds * 1000);
      DeviceEventEmitter.emit('KautukaBackground', null);
      await new Promise<void>((resolve) => setImmediate(resolve));
    }
  };
}

it('leaves losses silent by default and still reports revoked access', async () => {
  const tick = await backgroundChecks();
  const normal = wire.request.getMockImplementation()!;
  wire.request.mockRejectedValue(new Error('timeout'));
  await tick(0, 45, 90);
  expect(wire.notifyEvent).not.toHaveBeenCalled();
  wire.request.mockImplementation(normal);
  overrides['/api/approvals/pending'] = response({}, 401);
  await tick(135);
  expect(wire.notifyEvent).toHaveBeenCalledWith('revoked');
  expect(client.getSnapshot().status).toBe('revoked');
});

it('confirms sustained loss, ignores section failures and cancels one alert on recovery', async () => {
  const tick = await backgroundChecks(true);
  const normal = wire.request.getMockImplementation()!;
  const path = '/api/approvals/pending';
  const valid = overrides[path]!;
  overrides[path] = response({}, 503);
  await tick(0, 45, 90);
  expect(wire.notifyEvent).not.toHaveBeenCalled();
  wire.request.mockRejectedValue(new Error('timeout'));
  await tick(135);
  wire.request.mockImplementation(normal);
  await tick(180);
  wire.request.mockRejectedValue(new Error('timeout'));
  await tick(225, 270, 300);
  expect(wire.notifyEvent).not.toHaveBeenCalled();
  await tick(315, 360);
  expect(wire.notifyEvent.mock.calls).toEqual([['offline']]);
  wire.request.mockImplementation(normal);
  overrides[path] = valid;
  await tick(405);
  expect(wire.notifyEvent.mock.calls).toEqual([['offline'], ['online']]);
});

it('resumes an authenticated device, replays Narad and applies live frames once', async () => {
  await client.refresh();
  expect(client.getSnapshot().status).toBe('online');
  await client.open(client.getSnapshot().sessions[0]!);
  expect(client.getSnapshot().messages.map((m) => m.text)).toEqual(['Message 1']);
  const stream = wire.watch.mock.calls.find(([path]) => path.includes('/stream?'))!;
  expect(stream[0]).toContain('afterSessionSequence=1');
  for (const seq of [2, 2])
    DeviceEventEmitter.emit('KautukaEvent', {
      streamId: stream[1],
      data: JSON.stringify(authority(seq)),
    });
  expect(client.getSnapshot().messages.map((m) => m.text)).toEqual(['Message 1', 'Message 2']);
  overrides['/api/auth/me'] = response({}, 401);
  await client.refresh();
  expect(client.getSnapshot().status).toBe('revoked');
  expect(client.getSnapshot().messages).toEqual([]);
  expect(client.getSnapshot().settings).toEqual([]);
});

it('preserves a session creation intent across failed acknowledgements and keeps mirror metadata', async () => {
  await client.refresh();
  const path = '/api/narad/v1/sessions';
  overrides[path] = response({}, 503);
  await expect(client.create('helper')).rejects.toThrow();
  overrides[path] = response(record);
  await client.create('helper');
  const attempts = wire.request.mock.calls.filter(([, route]) => route === path);
  expect(attempts).toHaveLength(2);
  expect(attempts[0]).toEqual(attempts[1]);
  expect(JSON.parse(attempts[0]![2])).toEqual({
    agentId: 'helper',
    requestId: expect.any(String),
  });
  expect(client.getSnapshot().sessions.map((item) => item.destinations)).toEqual([['Slack']]);
});

it('keeps a healthy live chat idle and resumes a dropped stream from its last applied frame', async () => {
  jest.useFakeTimers();
  try {
    await client.refresh();
    let end!: () => void;
    wire.watch.mockImplementationOnce(
      () =>
        new Promise<void>((resolve) => {
          end = resolve;
        }),
    );
    await client.open(client.getSnapshot().sessions[0]!);
    const streams = () => wire.watch.mock.calls.filter(([path]) => path.includes('/stream?'));
    overrides['/api/narad/v1/sessions/session-1/events?agentId=helper&limit=500&afterSessionSequence=2'] =
      response({ events: [], nextSessionSequence: null });
    wire.request.mockClear();
    await jest.advanceTimersByTimeAsync(20000);
    expect(wire.request).not.toHaveBeenCalled();
    DeviceEventEmitter.emit('KautukaEvent', {
      streamId: streams()[0]![1],
      data: JSON.stringify(authority(2)),
    });
    end();
    await jest.advanceTimersByTimeAsync(220);
    expect(streams()[1]![0]).toContain('afterSessionSequence=2');
    expect(wire.request).not.toHaveBeenCalled();
    await client.refresh();
    expect(streams()).toHaveLength(2);
  } finally {
    unsubscribe();
    jest.useRealTimers();
  }
});

it('reconnects a silent live socket but keeps a heartbeating one without polling history', async () => {
  jest.useFakeTimers();
  try {
    await client.refresh();
    await client.open(client.getSnapshot().sessions[0]!);
    const streams = () => wire.watch.mock.calls.filter(([path]) => path.includes('/stream?'));
    const first = streams()[0]!;
    wire.request.mockClear();
    for (let n = 0; n < 4; n++) {
      await jest.advanceTimersByTimeAsync(15000);
      DeviceEventEmitter.emit('KautukaEvent', {
        streamId: first[1],
        data: JSON.stringify({ type: 'server.heartbeat' }),
      });
    }
    expect(streams()).toHaveLength(1);
    expect(wire.request.mock.calls.some(([, path]) => path.includes('/events?'))).toBe(false);
    await jest.advanceTimersByTimeAsync(45500);
    expect(streams()).toHaveLength(2);
    expect(streams()[1]![0]).toContain('afterSessionSequence=1');
  } finally {
    unsubscribe();
    jest.useRealTimers();
  }
});
it('checks the missing tail immediately on foreground without loading settings or waiting on the inbox', async () => {
  unsubscribe();
  const listener = jest.spyOn(AppState, 'addEventListener');
  wire.privacySettings.mockResolvedValue({ alerts: true });
  unsubscribe = client.subscribe(() => {});
  const change = listener.mock.calls[0]![1] as (value: string) => void;
  await client.refresh();
  await client.open(client.getSnapshot().sessions[0]!);
  change('background');
  await Promise.resolve();
  const path = '/api/narad/v1/sessions/session-1/events?agentId=helper&limit=500&afterSessionSequence=1';
  overrides[path] = response({ events: [authority(2)], nextSessionSequence: null });
  wire.request.mockClear();
  change('active');
  expect(wire.request.mock.calls[0]![1]).toBe(path);
  await new Promise<void>((resolve) => setImmediate(resolve));
  expect(client.getSnapshot().messages.at(-1)?.text).toBe('Message 2');
  expect(wire.request.mock.calls.some(([, p]) => p.startsWith('/api/settings/'))).toBe(false);
});
it('recovers just missing events on refresh and ignores overlapping live delivery', async () => {
  await client.refresh();
  await client.open(client.getSnapshot().sessions[0]!);
  const stream = wire.watch.mock.calls.find(([path]) => path.includes('/stream?'))!;
  const path = '/api/narad/v1/sessions/session-1/events?agentId=helper&limit=500&afterSessionSequence=1';
  overrides[path] = response({ events: [authority(2), authority(3)], nextSessionSequence: null });
  await client.refresh();
  await new Promise<void>((resolve) => setImmediate(resolve));
  expect(client.getSnapshot().messages.map((m) => m.text)).toEqual(['Message 1', 'Message 2', 'Message 3']);
  for (const n of [2, 3, 4])
    DeviceEventEmitter.emit('KautukaEvent', { streamId: stream[1], data: JSON.stringify(authority(n)) });
  expect(client.getSnapshot().messages.map((m) => m.text)).toEqual([
    'Message 1',
    'Message 2',
    'Message 3',
    'Message 4',
  ]);
  expect(wire.watch.mock.calls.filter(([p]) => p.includes('/stream?'))).toHaveLength(1);
});
function replyFrames() {
  const stream = wire.watch.mock.calls.find(([path]) => path.includes('/stream?'))!;
  const send = (event: object) =>
    DeviceEventEmitter.emit('KautukaEvent', { streamId: stream[1], data: JSON.stringify(event) });
  const event = (seq: number, type: string, body: object = {}) => ({
    type,
    protocolVersion: 'narad/v1',
    sessionId: record.id,
    eventId: 'event-' + seq,
    sessionSequence: seq,
    timestamp: record.createdAt,
    runId: 'root',
    rootRunId: 'root',
    sequence: seq - 1,
    ...body,
  });
  return { send, event };
}

it.each([
  ['run.finished', undefined, true],
  ['run.error', 'Run failed', false],
  ['run.cancelled', 'Stopped', true],
] as const)('recovers a missing %s after text completion without assuming success', async (type, stage, text) => {
  jest.useFakeTimers();
  try {
    await client.refresh();
    await client.open({ ...client.getSnapshot().sessions[0]!, activeRootRunId: 'root' });
    const { send, event } = replyFrames();
    const messageId = 'answer';
    send(event(2, 'run.started', { trigger: 'user' }));
    send(event(3, 'message.text.started', { messageId, role: 'assistant', messageScope: 'run' }));
    if (text) send(event(4, 'message.text.delta', { messageId, delta: 'All done.' }));
    const cursor = text ? 5 : 4;
    send(event(cursor, 'message.text.completed', { messageId }));
    expect(client.getSnapshot().messages.at(-1)?.stage).toBe('Finishing…');
    expect(client.getSnapshot().sessions[0].activeRootRunId).toBe('root');
    wire.request.mockClear();
    const path = '/api/narad/v1/sessions/session-1/events?agentId=helper&limit=500&afterSessionSequence=' + cursor;
    const terminal = event(cursor + 1, type, { code: 'test', message: 'test', usage: { totalTokens: 42 } });
    overrides[path] = response({ events: [terminal], nextSessionSequence: null });
    send({ type: 'server.heartbeat' });
    await jest.advanceTimersByTimeAsync(1500);
    const row = client.getSnapshot().messages.at(-1)!;
    expect(row.stage).toBe(stage);
    expect(row.failure).toBe(type === 'run.error' ? 'test' : undefined);
    expect(row.pending).toBe(false);
    if (text) expect(row.text).toBe('All done.');
    expect(client.getSnapshot().sessions[0].activeRootRunId).toBeUndefined();
    send(terminal);
    await jest.advanceTimersByTimeAsync(18000);
    expect(wire.request.mock.calls.filter(([, url]) => url.includes('/events?'))).toHaveLength(1);
  } finally {
    unsubscribe();
    jest.useRealTimers();
  }
});

it('does not fetch history when a live terminal follows the completed message', async () => {
  jest.useFakeTimers();
  try {
    await client.refresh();
    await client.open(client.getSnapshot().sessions[0]!);
    const { send, event } = replyFrames();
    const messageId = 'answer';
    wire.request.mockClear();
    send(event(2, 'run.started', { trigger: 'user' }));
    send(event(3, 'message.text.started', { messageId, role: 'assistant', messageScope: 'run' }));
    send(event(4, 'message.text.delta', { messageId, delta: 'Hello' }));
    send(event(5, 'message.text.completed', { messageId }));
    await jest.advanceTimersByTimeAsync(300);
    send(event(6, 'run.finished', { response: 'Hello' }));
    await jest.advanceTimersByTimeAsync(18000);
    expect(client.getSnapshot().messages.at(-1)?.stage).toBeUndefined();
    expect(wire.request.mock.calls.some(([, url]) => url.includes('/events?'))).toBe(false);
  } finally {
    unsubscribe();
    jest.useRealTimers();
  }
});

it('repairs a partial answer despite heartbeats without resending or replacing the stream', async () => {
  jest.useFakeTimers();
  try {
    await client.refresh();
    await client.open(client.getSnapshot().sessions[0]!);
    const { send, event } = replyFrames();
    const messageId = 'essay';
    send(event(2, 'run.started', { trigger: 'user' }));
    send(event(3, 'message.text.started', { messageId, role: 'assistant', messageScope: 'run' }));
    wire.request.mockClear();
    for (let i = 4; i <= 6; i++) {
      send(event(i, 'message.text.delta', { messageId, delta: 'word ' }));
      await jest.advanceTimersByTimeAsync(2000);
    }
    const reads = () => wire.request.mock.calls.filter(([, path]) => path.includes('/events?'));
    expect(reads()).toHaveLength(0);
    expect(client.getSnapshot().messages.at(-1)).toMatchObject({ pending: true, text: 'word word word ' });
    const path = '/api/narad/v1/sessions/session-1/events?agentId=helper&limit=500&afterSessionSequence=6';
    overrides[path] = response({ events: [], nextSessionSequence: null });
    send({ type: 'server.heartbeat' });
    await jest.advanceTimersByTimeAsync(3000);
    expect(reads()).toHaveLength(1);
    const tail = [
      event(7, 'message.text.delta', { messageId, delta: 'end' }),
      event(8, 'message.text.completed', { messageId }),
      event(9, 'run.finished', { response: 'word word word end' }),
    ];
    overrides[path] = response({ events: tail, nextSessionSequence: null });
    send({ type: 'server.heartbeat' });
    await jest.advanceTimersByTimeAsync(16000);
    expect(client.getSnapshot().messages.at(-1)).toMatchObject({ pending: false, text: 'word word word end' });
    tail.forEach(send);
    await jest.advanceTimersByTimeAsync(20000);
    expect(client.getSnapshot().messages.at(-1)?.text).toBe('word word word end');
    expect(reads().map(([, url]) => url)).toEqual([path, path]);
    expect(wire.watch.mock.calls.filter(([url]) => url.includes('/stream?'))).toHaveLength(1);
    expect(wire.request.mock.calls.some(([method]) => method === 'POST')).toBe(false);
  } finally {
    unsubscribe();
    jest.useRealTimers();
  }
});

it('recovers a long reasoning and essay stream across pages and ignores a repeated terminal event', async () => {
  await client.refresh();
  await client.open(client.getSnapshot().sessions[0]!);
  const stream = wire.watch.mock.calls.find(([path]) => path.includes('/stream?'))!;
  const events: object[] = [];
  const append = (type: string, body: object) => {
    const seq = events.length + 2;
    events.push({
      type,
      sessionId: record.id,
      protocolVersion: 'narad/v1',
      eventId: 'essay-' + seq,
      timestamp: record.createdAt,
      sessionSequence: seq,
      sequence: seq - 1,
      runId: 'essay',
      rootRunId: 'essay',
      ...body,
    });
  };
  const messageId = 'long-reply';
  const part = { reasoningId: 'why', messageId };
  append('run.started', { trigger: 'user' });
  append('message.text.started', { messageId, role: 'assistant', messageScope: 'run' });
  append('reasoning.started', part);
  for (let i = 0; i < 507; i++) append('reasoning.delta', { ...part, delta: 'Checking. ' });
  append('reasoning.completed', part);
  const words = Array.from({ length: 3000 }, (_, i) => 'word' + i + ' ');
  for (const delta of words) append('message.text.delta', { messageId, delta });
  append('message.text.completed', { messageId });
  append('run.finished', { response: words.join('') });
  const path = '/api/narad/v1/sessions/session-1/events?agentId=helper&limit=500&afterSessionSequence=';
  for (let i = 0; i < events.length; i += 500) {
    overrides[path + (i + 1)] = response({
      events: events.slice(i, i + 500),
      nextSessionSequence: i + 500 < events.length ? i + 501 : null,
    });
  }
  await client.refresh();
  await new Promise<void>((resolve) => setImmediate(resolve));
  DeviceEventEmitter.emit('KautukaEvent', { streamId: stream[1], data: JSON.stringify(events.at(-1)) });
  expect(client.getSnapshot().messages.filter((m) => m.id === messageId)).toMatchObject([
    { text: words.join(''), reasoning: 'Checking. '.repeat(507), pending: false, reasoningLive: false },
  ]);
});

it('paints ordered partial Narad text before the response finishes', async () => {
  jest.useFakeTimers();
  try {
    await client.refresh();
    await client.open({
      ...client.getSnapshot().sessions[0]!,
      activeRootRunId: 'root',
      status: 'In progress',
    });
    const stream = wire.watch.mock.calls.find(([path]) => path.includes('/stream?'))!;
    const frame = (seq: number, type: string, body: object) =>
      DeviceEventEmitter.emit('KautukaEvent', {
        streamId: stream[1],
        data: JSON.stringify({
          type,
          protocolVersion: 'narad/v1',
          sessionId: record.id,
          eventId: 'event-' + seq,
          sessionSequence: seq,
          timestamp: '2026-08-05T00:00:00Z',
          runId: 'root',
          rootRunId: 'root',
          sequence: seq - 1,
          ...body,
        }),
      });
    frame(2, 'run.started', { trigger: 'user' });
    frame(3, 'message.text.started', { messageId: 'reply', role: 'assistant', messageScope: 'run' });

    const part = { reasoningId: 'why', messageId: 'reply' };
    frame(4, 'reasoning.started', part);
    frame(5, 'reasoning.delta', { ...part, delta: 'Checking ' });
    frame(6, 'reasoning.delta', { ...part, delta: 'the dates.' });
    await jest.advanceTimersByTimeAsync(20);
    expect(client.getSnapshot().messages.at(-1)).toMatchObject({
      reasoning: 'Checking the dates.',
      reasoningLive: true,
      text: '',
    });
    frame(7, 'reasoning.completed', part);
    expect(client.getSnapshot().messages.at(-1)?.reasoningLive).toBe(false);
    frame(8, 'message.text.delta', { messageId: 'reply', delta: 'Hel' });
    frame(9, 'message.text.delta', { messageId: 'reply', delta: 'lo' });
    await jest.advanceTimersByTimeAsync(20);
    expect(client.getSnapshot().messages.at(-1)).toMatchObject({ text: 'Hello', pending: true });
    frame(10, 'message.text.delta', { messageId: 'reply', delta: '!' });
    frame(11, 'message.text.completed', { messageId: 'reply', text: 'Hello!' });
    expect(client.getSnapshot().messages.at(-1)).toMatchObject({
      text: 'Hello!',
      reasoning: 'Checking the dates.',
      reasoningLive: false,
    });
  } finally {
    unsubscribe();
    jest.useRealTimers();
  }
});

it('restarts live turn labels on the next prompt and retains each completed action', async () => {
  await client.refresh();
  await client.open({ ...client.getSnapshot().sessions[0]!, activeRootRunId: 'root', status: 'In progress' });
  const stream = wire.watch.mock.calls.find(([path]) => path.includes('/stream?'))!;
  const frame = (seq: number, type: string, body: object) =>
    DeviceEventEmitter.emit('KautukaEvent', {
      streamId: stream[1],
      data: JSON.stringify({
        type,
        protocolVersion: 'narad/v1',
        sessionId: record.id,
        eventId: 'event-' + seq,
        sessionSequence: seq,
        timestamp: '2026-08-05T00:00:00Z',
        runId: 'root',
        rootRunId: 'root',
        sequence: seq - 1,
        ...body,
      }),
    });
  let seq = 2;
  for (const [runId, first] of [['root', 8], ['next', 10]] as const) {
    let sequence = 0;
    const send = (type: string, body: object) =>
      frame(seq++, type, { runId, rootRunId: runId, sequence: ++sequence, ...body });
    send('run.started', { trigger: 'user' });
    send('message.text.started', { messageId: 'reply-' + runId, role: 'assistant', messageScope: 'run' });
    for (const ordinal of [first, first + 1]) {
      for (const status of ['active', 'completed']) {
        send('progress.recorded', {
          progressId: 'agent-turn:' + runId + ':' + ordinal,
          privacy: 'public',
          category: 'agent.turn',
          label: 'Agent turn ' + ordinal,
          status,
        });
        expect(client.getSnapshot().messages.at(-1)?.actions?.at(-1)).toMatchObject({
          label: 'Agent turn ' + (ordinal - first + 1),
          status,
        });
      }
    }
    send('run.finished', {});
  }
  const replies = client.getSnapshot().messages.slice(-2);
  expect(replies.map((row) => row.actions?.map((action) => action.label))).toEqual([
    ['Agent turn 1', 'Agent turn 2'],
    ['Agent turn 1', 'Agent turn 2'],
  ]);
});

it('clears stale directory and unfinished bubble state for the completed root only', async () => {
  await client.refresh();
  await client.open({ ...client.getSnapshot().sessions[0]!, activeRootRunId: 'root', status: 'In progress' });
  const stream = wire.watch.mock.calls.find(([path]) => path.includes('/stream?'))!;
  const frame = (seq: number, type: string, body: object) =>
    DeviceEventEmitter.emit('KautukaEvent', {
      streamId: stream[1],
      data: JSON.stringify({
        type,
        protocolVersion: 'narad/v1',
        sessionId: record.id,
        eventId: 'event-' + seq,
        sessionSequence: seq,
        timestamp: '2026-08-05T00:00:00Z',
        runId: 'root',
        rootRunId: 'root',
        sequence: seq - 1,
        ...body,
      }),
    });
  frame(2, 'run.started', { trigger: 'user' });
  frame(3, 'message.text.started', { messageId: 'reply', role: 'assistant', messageScope: 'run' });
  expect(client.getSnapshot().messages.at(-1)?.pending).toBe(true);
  frame(4, 'progress.recorded', {
    progressId: 'model',
    privacy: 'public',
    category: 'model',
    label: 'Preparing preview',
    status: 'active',
  });
  expect(client.getSnapshot().messages.at(-1)?.actions?.[0]?.label).toBe('Preparing preview');
  frame(5, 'progress.recorded', {
    progressId: 'model',
    privacy: 'public',
    category: 'model',
    label: 'Preparing preview',
    status: 'completed',
  });
  frame(6, 'run.finished', { usage: { promptTokens: 123, completionTokens: 45, totalTokens: 168 } });
  expect(client.getSnapshot().messages.at(-1)?.usage?.totalTokens).toBe(168);
  expect(client.getSnapshot().messages.at(-1)?.actions).toHaveLength(1);
  expect(client.getSnapshot().messages.at(-1)?.time).toBe('2026-08-05T00:00:00Z');
  expect(client.getSnapshot().messages.at(-1)?.pending).toBe(false);
  expect(client.getSnapshot().sessions[0]?.activeRootRunId).toBeUndefined();
  const directory = '/api/narad/v1/sessions?limit=200';
  overrides[directory] = response({ sessions: [{ ...record, activeRootRunId: 'root' }], nextCursor: null });
  await client.refresh();
  expect(client.getSnapshot().sessions[0]?.activeRootRunId).toBeUndefined();
  overrides[directory] = response({ sessions: [{ ...record, activeRootRunId: 'next' }], nextCursor: null });
  await client.refresh();
  expect(client.getSnapshot().sessions[0]?.activeRootRunId).toBe('next');
});

it('reattaches after a missing echo without repeating the prompt', async () => {
  jest.useFakeTimers();
  try {
    await client.refresh();
    await client.open(client.getSnapshot().sessions[0]!);
    await client.send('One request');
    await jest.advanceTimersByTimeAsync(3100);
    expect(wire.watch.mock.calls.filter(([path]) => path.includes('/stream?'))).toHaveLength(2);
    expect(
      wire.request.mock.calls.filter(([method, path]) => method === 'POST' && path.endsWith('/messages')),
    ).toHaveLength(1);
    expect(wire.rememberAsk).toHaveBeenCalledWith(null, record.agentId, record.id);
  } finally {
    unsubscribe();
    jest.useRealTimers();
  }
});
it('keeps a sent prompt until the matching journal echo even with repeated text', async () => {
  await client.refresh();
  await client.open(client.getSnapshot().sessions[0]!);
  await client.send('Again');
  await client.send('Again');
  const sent = client.getSnapshot().outgoing!;
  expect(sent).toHaveLength(2);
  const stream = wire.watch.mock.calls.find(([path]) => path.includes('/stream?'))!;
  const root = sent[0]!.root;
  DeviceEventEmitter.emit('KautukaEvent', {
    streamId: stream[1],
    data: JSON.stringify({ ...authority(2), content: 'Again', runId: root, rootRunId: root, sequence: 1 }),
  });
  expect(client.getSnapshot().outgoing).toEqual([sent[1]]);
  expect(client.getSnapshot().messages.at(-1)?.text).toBe('Again');
});

it('lists and removes queued follow-ups while a run is active', async () => {
  const path = '/api/narad/v1/agents/helper/sessions/session-1/queue';
  const queue = { messages: [{ id: 'next', content: 'Later' }], throughOrder: 3 };
  overrides[path] = response(queue);
  await client.refresh();
  await client.open({ ...client.getSnapshot().sessions[0]!, activeRootRunId: 'running' });
  await client.send('Later');
  await Promise.resolve();
  expect(client.getSnapshot().queue).toEqual(queue);
  expect(client.getSnapshot().outgoing?.[0]?.text).toBe('Later');
  await client.removeQueued!({ messageId: 'next' });
  expect(wire.request).toHaveBeenCalledWith('POST', path + '/remove', JSON.stringify({ messageId: 'next' }));
});

it('keeps the same request ID when retrying after an uncertain send', async () => {
  await client.refresh();
  await client.open(client.getSnapshot().sessions[0]!);
  const path = '/api/narad/v1/agents/helper/sessions/session-1/messages';
  overrides[path] = response({}, 503);
  await expect(client.send('Hello')).rejects.toThrow();
  delete overrides[path];
  await client.send('Hello');
  const sends = wire.request.mock.calls.filter(([, route]) => route === path);
  expect(sends).toHaveLength(2);
  expect(sends[0]![2]).toBe(sends[1]![2]);
});

it('keeps chat usable when network requests cannot be loaded without claiming the inbox is clear', async () => {
  overrides['/api/network-access/requests'] = response({}, 503);
  await client.refresh();
  expect(client.getSnapshot().inboxAvailable).toBe(false);
  expect(client.getSnapshot().status).toBe('online');
  expect(client.getSnapshot().sessions).toHaveLength(1);
});

it('waits for saved pairing restoration before offering setup', async () => {
  expect(client.getSnapshot().status).toBe('connecting');
  wire.restore.mockRejectedValueOnce(new Error('Network unavailable'));
  await client.refresh();
  expect(client.getSnapshot().status).toBe('offline');
  wire.restore.mockResolvedValueOnce(false);
  const retry = client.refresh();
  expect(client.getSnapshot().status).toBe('connecting');
  await retry;
  expect(client.getSnapshot().status).toBe('unpaired');
});

it('requires manual disconnect before replacing a paused or revoked identity', async () => {
  overrides['/api/auth/me'] = response({}, 401);
  await client.refresh();
  expect(client.getSnapshot().status).toBe('revoked');
  await client.pair('new');
  expect(wire.pair).not.toHaveBeenCalled();
  await client.disconnect();
  wire.restore.mockResolvedValue(false);
  wire.pair.mockResolvedValue('021455');
  await client.pair('new');
  expect(client.getSnapshot()).toMatchObject({
    status: 'confirm',
    pairingCode: '021455',
  });
  await client.confirm();
  expect(client.getSnapshot().status).toBe('confirm');
  overrides['/api/auth/me'] = response(me);
  await client.confirm();
  expect(client.getSnapshot().status).toBe('online');
});

it('allows a member to check their own phone and preserves network decision revision', async () => {
  await client.refresh();
  const decisions = client.getSnapshot().decisions;
  expect(decisions.map((d) => d.id)).toEqual(['example', 'phone']);
  await client.decide(decisions[0]!, 'allow');
  expect(wire.request).toHaveBeenCalledWith(
    'POST',
    '/api/network-access/requests/example/decision',
    JSON.stringify({ allow: true, scope: 'agent', expectedRevision: 17 }),
  );
  await client.decide(decisions[1]!, 'approve');
  expect(wire.request).toHaveBeenCalledWith(
    'POST',
    '/api/remote/devices/phone/approve',
    JSON.stringify({ code: '432876' }),
  );
  expect(client.getSnapshot().settings.some((item) => item.group === 'Providers')).toBe(false);
});

it('saves the selected profile ID and reads it back after switching the agent model', async () => {
  overrides['/api/settings/models'] = response({
    models: [
      { id: 'model', providerId: 'local', modelName: 'first:latest' },
      { id: 'second', providerId: 'local', modelName: 'second:12b' },
    ],
  });
  await client.refresh();
  const item = client.getSnapshot().settings.find((entry) => entry.agent)!;
  await client.configure(item, 'save', { model: 'second' });
  const put = wire.request.mock.calls.find(([method]) => method === 'PUT')!;
  expect(JSON.parse(put[2]).modelId).toBe('second');
  overrides['/api/settings/agents'] = response({ agents: [{ ...agent, modelId: 'second' }] });
  await client.refresh();
  const saved = client.getSnapshot().settings.find((entry) => entry.agent)!;
  expect(saved.fields?.find((field) => field.id === 'model')?.value).toBe('second');
  expect(saved.detail).toContain('second:12b');
});

it('checks agent revision before saving and preserves other settings', async () => {
  await client.refresh();
  const item = client.getSnapshot().settings.find((entry) => entry.agent)!;
  overrides['/api/settings/agents'] = response({
    agents: [{ ...agent, revision: 4 }],
  });
  await expect(client.configure(item, 'save', { model: 'model', prompt: 'Changed' })).rejects.toThrow();
  expect(wire.request.mock.calls.some(([method]) => method === 'PUT')).toBe(false);
  overrides['/api/settings/agents'] = response({ agents: [agent] });
  await client.configure(item, 'save', { model: 'model', prompt: 'Changed' });
  const put = wire.request.mock.calls.find(([method]) => method === 'PUT')!;
  expect(JSON.parse(put[2])).toMatchObject({
    systemPrompt: 'Changed',
    approvalConfig: agent.approvalConfig,
  });
});

it('keeps unrelated policy while changing file access and approvals', async () => {
  overrides['/api/settings/agents'] = response({
    agents: [
      { ...agent, sandbox: { enabled: true }, mcpBindings: [{ connectorId: 'docs', context: 'OwnContextWithEditableAgentFiles' }] },
    ],
  });
  overrides['/api/connectors'] = response({
    connectors: [
      {
        id: 'docs',
        name: 'Office',
        enabled: true,
        scope: 'system',
        transport: 'container',
        toolNames: ['edit'],
      },
    ],
  });
  await client.refresh();
  const item = client.getSnapshot().settings.find((entry) => entry.agent)!;
  expect(item.fields?.find(f => f.id === JSON.stringify(['docs']))).toMatchObject({ value: 'OwnContextWithEditableAgentFiles', choices: [{ label: 'No access' }, { label: 'Can read' }, { label: 'Can edit' }] });
  await expect(client.configure(item, 'save', {
    [JSON.stringify(['docs'])]: 'AgentContext',
  })).rejects.toThrow('Invalid connector choice');
  await client.configure(item, 'save', {
    [JSON.stringify(['docs'])]: 'OwnContextWithAgentFiles',
    [JSON.stringify(['docs', 'edit'])]: 'ask',
  });
  const put = wire.request.mock.calls.find(([method]) => method === 'PUT')!;
  expect(JSON.parse(put[2])).toMatchObject({
    mcpBindings: [{ connectorId: 'docs', context: 'OwnContextWithAgentFiles' }],
    approvalConfig: {
      ...agent.approvalConfig,
      requireMcpIds: ['docs'],
      requireMcpFunctionFilters: { docs: ['edit'] },
    },
  });
});

it('limits secret transfer to the draft and drops failed connector drafts', async () => {
  await client.refresh();
  const item = client.getSnapshot().settings.find((entry) => entry.id === 'new-connector')!;
  overrides['/api/credentials/connector-drafts'] = response({
    draftId: 'draft',
  });
  overrides['/api/connectors/drafts/draft/test'] = response({ success: false });
  await expect(
    client.configure(item, 'save', {
      name: 'Search',
      url: 'https://example.org/mcp',
      token: 'secret-value',
    }),
  ).rejects.toThrow();
  expect(
    wire.request.mock.calls.filter(([, , body]) => body.includes('secret-value')).map(([, path]) => path),
  ).toEqual(['/api/credentials/connector-drafts']);
  expect(wire.request).toHaveBeenCalledWith('DELETE', '/api/credentials/connector-drafts/draft', '');
  expect(wire.request.mock.calls.some(([, route]) => route.endsWith('/save'))).toBe(false);
});

it('restores the pending confirmation number without claiming a second time', async () => {
  wire.pendingCode.mockResolvedValueOnce('023450');
  const app = mobileClient();
  await app.refresh();
  expect(app.getSnapshot()).toMatchObject({
    status: 'confirm',
    pairingCode: '023450',
  });
  expect(wire.pair).not.toHaveBeenCalled();
});

it('validates runtime limits and preserves unrelated persona and runtime options', async () => {
  const persona = {
    tone: 'neutral',
    style: 'helper',
    temperature: 0.4,
    verbosity: 'normal',
    icon: '🧭',
    color: '#2563EB',
  };
  overrides['/api/settings/agents'] = response({
    agents: [{ ...agent, persona, runtime: { hitlExpiryAction: 'abort', maxParallelTools: 3 } }],
  });
  await client.refresh();
  const item = client.getSnapshot().settings.find((entry) => entry.agent)!;
  expect(client.getSnapshot().agents[0]).toEqual({
    id: agent.id,
    name: agent.name,
    icon: '🧭',
    color: '#2563EB',
  });
  expect(item.agent).toMatchObject({ icon: '🧭', color: '#2563EB' });
  await expect(client.configure(item, 'save', { maxParallelTools: '65' })).rejects.toThrow();
  await expect(client.configure(item, 'save', { temperature: '2' })).rejects.toThrow();
  expect(wire.request.mock.calls.some(([method]) => method === 'PUT')).toBe(false);
  await client.configure(item, 'save', {
    tone: 'formal',
    maxParallelTools: '',
    allowMultipleToolCalls: 'disabled',
  });
  const put = wire.request.mock.calls.find(([method]) => method === 'PUT')!;
  expect(JSON.parse(put[2])).toMatchObject({
    persona: { ...persona, tone: 'formal' },
    runtime: { hitlExpiryAction: 'abort', maxParallelTools: null, allowMultipleToolCalls: false },
    approvalConfig: agent.approvalConfig,
  });
});

const roller = {
  ...agent,
  id: 'roller',
  name: 'Roller',
  toolExposure: { exposedAsTool: true, description: 'Dice', invocationTimeoutSeconds: 90 },
};
const assistant = {
  ...agent,
  name: 'My Assistant',
  approvalConfig: {
    ...agent.approvalConfig,
    agentToolIds: ['roller', 'other'],
    approvalRequiredAgentToolIds: ['roller', 'other'],
  },
  mcpBindings: [{ connectorId: 'docs', context: 'OwnContext' }],
};
async function agentEditor(caller = assistant) {
  overrides['/api/settings/agents'] = response({ agents: [caller, roller, { ...agent, id: 'hidden' }] });
  overrides['/api/connectors'] = response({
    connectors: [{ id: 'docs', name: 'Documents', scope: 'system', enabled: true, toolNames: ['read'] }],
  });
  await client.refresh();
  return client.getSnapshot().settings.find((entry) => entry.agent?.id === caller.id)!;
}
it.each(['off', 'on', ''])('saves per-agent reasoning %s without changing the model', async (level) => {
  const item = await agentEditor();
  expect(item.fields?.find((field) => field.id === 'reasoning')).toBeDefined();
  await client.configure(item, 'save', { reasoning: level });
  const put = wire.request.mock.calls.find(([method]) => method === 'PUT')!;
  expect(JSON.parse(put[2]).runtime.reasoning).toBe(level || null);
});

it.each(['off', 'on', 'ask'])('round trips Roller mode %s alongside connector settings', async (mode) => {
  const item = await agentEditor();
  expect(item.fields?.filter((f) => f.agentTool).map((f) => [f.label, f.value])).toEqual([
    ['Roller', 'ask'],
    ['other', 'ask'],
  ]);
  await client.configure(item, 'save', { 'agentTool:roller': mode, '["docs","read"]': 'ask' });
  const put = wire.request.mock.calls.find(([method]) => method === 'PUT')!;
  expect(JSON.parse(put[2]).approvalConfig).toMatchObject({
    timeoutSeconds: 100,
    agentToolIds: mode === 'off' ? ['other'] : ['roller', 'other'],
    approvalRequiredAgentToolIds: mode === 'ask' ? ['roller', 'other'] : ['other'],
    requireMcpFunctionFilters: { docs: ['read'] },
  });
});
it('requires a new decision if the target changed or disappeared', async () => {
  const item = await agentEditor();
  for (const targets of [
    [],
    [{ ...roller, revision: 4 }],
    [{ ...roller, enabled: false }],
    [{ ...roller, toolExposure: { exposedAsTool: false } }],
  ]) {
    overrides['/api/settings/agents'] = response({ agents: [assistant, ...targets] });
    await expect(client.configure(item, 'save', { 'agentTool:roller': 'on' })).rejects.toThrow();
  }
  expect(wire.request.mock.calls.some(([method]) => method === 'PUT')).toBe(false);
});
it('blocks nested delegation and preserves tool metadata when changing exposure', async () => {
  const item = await agentEditor();
  await expect(client.configure(item, 'save', { exposure: 'yes' })).rejects.toThrow();
  const target = client.getSnapshot().settings.find((entry) => entry.agent?.id === 'roller')!;
  expect(target.fields?.some((f) => f.agentTool)).toBe(false);
  await client.configure(target, 'save', { exposure: 'no' });
  expect(JSON.parse(wire.request.mock.calls.find(([method]) => method === 'PUT')![2]).toolExposure).toEqual({
    ...roller.toolExposure,
    exposedAsTool: false,
  });
});
it('adds approval when enabling an agent with Ask first', async () => {
  const item = await agentEditor({
    ...assistant,
    approvalConfig: { ...assistant.approvalConfig, agentToolIds: [], approvalRequiredAgentToolIds: [] },
  });
  await client.configure(item, 'save', { 'agentTool:roller': 'ask' });
  expect(
    JSON.parse(wire.request.mock.calls.find(([method]) => method === 'PUT')![2]).approvalConfig,
  ).toMatchObject({ agentToolIds: ['roller'], approvalRequiredAgentToolIds: ['roller'] });
});

it('uses normal tool permissions for built-ins without adding a connector', async () => {
  const group = '@built-in';
  const name = 'send_file_to_chat';
  const caller = { ...assistant, builtInTools: [{ group, name, label: 'Send files', description: 'Share a copy' }] };
  const item = await agentEditor(caller);
  const id = JSON.stringify([group, name]);
  expect(item.fields?.find(f => f.id === id)?.value).toBe('on');
  await client.configure(item, 'save', { [id]: 'ask' });
  const put = JSON.parse(wire.request.mock.calls.find(([method]) => method === 'PUT')![2]);
  expect(put.approvalConfig.requireMcpFunctionFilters[group]).toEqual([name]);
  expect(put.approvalConfig.requireMcpIds).not.toContain(group);
  expect(put.mcpBindings).toEqual(caller.mcpBindings);
});

it('downloads a linked working file through the authenticated session asset URL', async () => {
  overrides['/api/sessions/session-1/assets'] = response({
    assets: [{ id: 'asset-live', fileName: 'Live.txt', origin: 'agentOutput' }],
  });
  await client.refresh();
  await client.open(client.getSnapshot().sessions[0]!);
  await new Promise<void>((resolve) => setImmediate(resolve));
  await client.download!('asset-live');
  expect(native.download).toHaveBeenCalledWith('/api/sessions/session-1/assets/asset-live', 'Live.txt');
  await client.download!('unknown');
  expect(native.download).toHaveBeenCalledTimes(1);
});

it('preserves the live Ask first layout on a connector-only update', async () => {
  const item = await agentEditor();
  await client.configure(item, 'save', { '["docs","read"]': 'off' });
  const put = wire.request.mock.calls.find(([method]) => method === 'PUT')!;
  expect(JSON.parse(put[2]).approvalConfig).toMatchObject({
    ...assistant.approvalConfig,
    disabledMcpFunctions: { docs: ['read'] },
  });
});
it('allows explicit removal of a missing target without touching Roller', async () => {
  const item = await agentEditor();
  await client.configure(item, 'save', { 'agentTool:other': 'off' });
  const put = wire.request.mock.calls.find(([method]) => method === 'PUT')!;
  expect(JSON.parse(put[2]).approvalConfig).toMatchObject({
    agentToolIds: ['roller'],
    approvalRequiredAgentToolIds: ['roller'],
  });
});

const skillCatalog = [
  { id: 'plan', name: 'Planning', enabled: true, packageHash: 'one', description: 'Plan a week' },
];
async function withSkills(enabled = true) {
  overrides['/api/skills'] = response({ skills: skillCatalog });
  overrides['/api/settings/agents'] = response({
    agents: [
      {
        ...agent,
        sandbox: { enabled, maxTimeout: 40 },
        skillAttachments: [{ skillId: 'plan', mode: enabled ? 2 : 0, context: 'OwnContextWithEditableAgentFiles' }],
        session: { maxHistoryRuns: 4, summaryModelId: 'private' },
      },
    ],
  });
  await client.refresh();
  return client.getSnapshot().settings.find((row) => row.agent)!;
}
it('shows two skill placements and separate isolated file grants', async () => {
  const item = await withSkills();
  expect(item.fields?.find((field) => field.id === 'context:plan')).toMatchObject({
    value: 'OwnContext',
    choices: [
      { id: 'OwnContext', label: 'Isolated' },
      { id: 'AgentContext', label: 'In agent sandbox' },
    ],
  });
  expect(item.fields?.find((field) => field.id === 'skillFiles:plan')).toMatchObject({
    value: 'OwnContextWithEditableAgentFiles',
    choices: [
      { id: 'OwnContext', label: 'No access' },
      { id: 'OwnContextWithReadOnlyAgentFiles', label: 'Can read' },
      { id: 'OwnContextWithEditableAgentFiles', label: 'Can edit' },
    ],
  });
});

it.each(['OwnContext', 'OwnContextWithReadOnlyAgentFiles', 'OwnContextWithEditableAgentFiles', 'AgentContext'])(
  'saves skill access %s independently of approval',
  async (context) => {
    const item = await withSkills();
    await client.configure(item, 'save', {
      'context:plan': context === 'AgentContext' ? context : 'OwnContext',
      'skillFiles:plan': context === 'AgentContext' ? 'OwnContextWithEditableAgentFiles' : context,
    });
    expect(JSON.parse(wire.request.mock.calls.find(([method]) => method === 'PUT')![2]).skillAttachments)
      .toEqual([{ skillId: 'plan', mode: 'require_approval', context }]);
  },
);

it('keeps numeric skill permissions, context and history settings when editing persona', async () => {
  const item = await withSkills();
  expect(item.fields?.find((f) => f.id === 'skill:plan')?.value).toBe('require_approval');
  await client.configure(item, 'save', { icon: '🧭', color: '#2563EB', memory: 'no' });
  expect(JSON.parse(wire.request.mock.calls.find(([method]) => method === 'PUT')![2])).toMatchObject({
    skillAttachments: [{ skillId: 'plan', mode: 'require_approval', context: 'OwnContextWithEditableAgentFiles' }],
    persona: { icon: '🧭', color: '#2563EB' },
    session: { memoryFactExtractionEnabled: false, maxHistoryRuns: 4, summaryModelId: 'private' },
  });
});
it('rejects a changed skill package before granting access', async () => {
  const item = await withSkills();
  overrides['/api/skills'] = response({ skills: [{ ...skillCatalog[0], packageHash: 'changed' }] });
  await expect(client.configure(item, 'save', { 'skill:plan': 'trusted' })).rejects.toThrow();
  expect(wire.request.mock.calls.some(([m]) => m === 'PUT')).toBe(false);
});
it('requires a sandbox and preserves its resource limits when setting up a skill', async () => {
  const item = await withSkills(false);
  await expect(client.configure(item, 'save', { 'skill:plan': 'trusted' })).rejects.toThrow();
  await client.configure(item, 'save', {
    'skill:plan': 'require_approval',
    'context:plan': 'OwnContext',
    'skillFiles:plan': 'OwnContext',
    sandbox: 'yes',
  });
  const write = JSON.parse(wire.request.mock.calls.find(([method]) => method === 'PUT')![2]);
  expect(write.sandbox).toEqual({ enabled: true, maxTimeout: 40 });
  expect(write.skillAttachments).toEqual([
    { skillId: 'plan', mode: 'require_approval', context: 'OwnContext' },
  ]);
});
it('creates a personal agent with no tools or sandbox', async () => {
  await client.refresh();
  const item = client.getSnapshot().settings.find((row) => row.id === 'add-agent')!;
  await client.configure(item, 'create', { name: 'Scout', model: 'model' });
  expect(JSON.parse(wire.request.mock.calls.find(([method]) => method === 'PUT')![2])).toMatchObject({
    name: 'Scout',
    modelId: 'model',
    superExecMode: 'disabled',
    mcpBindings: [],
    skillAttachments: [],
    sandbox: { enabled: false },
  });
});
it('limits Telegram changes to the selected agent and never includes the token in settings', async () => {
  overrides['/api/settings/me/channels'] = response({
    channels: [{ providerKey: 'telegram', registrationId: 'user:default', status: 'ACTIVE', paired: true }],
  });
  overrides['/api/settings/me/channels/telegram'] = response({ success: true });
  await client.refresh();
  const item = client.getSnapshot().settings.find((row) => row.agent)!;
  await client.configure(item, 'bot', { botToken: 'example' });
  expect(wire.request).toHaveBeenCalledWith(
    'PUT',
    '/api/settings/me/channels/telegram',
    JSON.stringify({
      attachmentRole: 'agent',
      attachmentSubject: agent.id,
      clear: false,
      settings: { bot_token: 'example' },
    }),
  );
  expect(JSON.stringify(client.getSnapshot().settings)).not.toContain('example');
});

it('copies saved identity and instructions without inheriting agent permissions', async () => {
  overrides['/api/settings/agents'] = response({
    agents: [
      {
        ...agent,
        persona: { icon: '🎲' },
        toolExposure: { exposedAsTool: true },
        sandbox: { enabled: true },
        approvalConfig: { agentToolIds: ['other'] },
        skillAttachments: [{ skillId: 'plan', mode: 1 }],
        mcpBindings: [{ connectorId: 'docs' }],
      },
    ],
  });
  await client.refresh();
  const item = client.getSnapshot().settings.find((row) => row.agent)!;
  await expect(client.configure(item, 'duplicate', { copyName: ' assistant ' })).rejects.toThrow();
  await client.configure(item, 'duplicate', { copyName: ' Scout ' });
  const puts = wire.request.mock.calls.filter(([m]) => m === 'PUT');
  expect(puts).toHaveLength(1);
  expect(puts[0]![1]).toMatch(/^\/api\/settings\/agents\/agent-id-/);
  const payload = JSON.parse(puts[0]![2]);
  expect(payload).toMatchObject({
    name: 'Scout',
    modelId: agent.modelId,
    systemPrompt: agent.systemPrompt,
    persona: { icon: '🎲' },
    mcpBindings: [],
    skillAttachments: [],
    sandbox: { enabled: false },
    toolExposure: { exposedAsTool: false },
  });
  expect(payload.approvalConfig).toBeUndefined();
});
it('loads saved revisions newest first and requests only a selected comparison', async () => {
  const path = '/api/settings/agents/helper/revisions';
  overrides[path] = response({ revisions: [{ revision: 1 }, { revision: 3 }] });
  overrides[path + '/3/diff'] = response({
    changes: [{ settingName: 'Tone', before: 'neutral', after: 'friendly' }],
  });
  await client.refresh();
  const item = client.getSnapshot().settings.find((row) => row.agent)!;
  expect(await client.revisions(item)).toEqual([{ revision: 3 }, { revision: 1 }]);
  await expect(client.changes(item, 0)).rejects.toThrow();
  expect(await client.changes(item, 3)).toHaveLength(1);
  expect(wire.request.mock.calls.filter(([, p]) => p.includes('/revisions')).map(([, p]) => p)).toEqual([
    path,
    path + '/3/diff',
  ]);
});

it('keeps user memories out of startup and invalidates the editor when leaving', async () => {
  overrides['/api/memories/personal'] = response([
    { id: 'n', targetType: 'user', title: 'Note', content: 'private', updatedAt: 'a' },
  ]);
  await client.refresh();
  expect(wire.request.mock.calls.some(([, path]) => path.includes('/memories/'))).toBe(false);
  const [note] = await client.openGroup!('Memory', '');
  expect(note!.title).toBe('Note');
  expect(JSON.stringify(client.getSnapshot())).not.toContain('private');
  client.closeGroup!();
  await expect(client.configure(note!, 'remove')).rejects.toThrow();
  expect(wire.request.mock.calls.some(([m]) => m === 'DELETE')).toBe(false);
  await expect(client.openGroup!('Members', '')).rejects.toThrow();
});
it('allows admins to update import flags only after rechecking a member', async () => {
  overrides['/api/auth/me'] = response({ ...me, role: 'admin' });
  const member = {
    id: 'person',
    role: 'user',
    active: true,
    username: 'Person',
    canImportSkills: false,
    canImportConnectors: false,
  };
  overrides['/api/remote/members'] = response({ members: [member] });
  await client.refresh();
  const [item] = await client.openGroup!('Members', '');
  const values = { canImportConnectors: 'no', canImportSkills: 'yes' };
  overrides['/api/remote/members'] = response({ members: [{ ...member, role: 'admin' }] });
  await expect(client.configure(item!, 'save', values)).rejects.toThrow();
  overrides['/api/remote/members'] = response({ members: [member] });
  await client.configure(item!, 'save', values);
  expect(wire.request).toHaveBeenCalledWith(
    'PUT',
    '/api/settings/users/person/import-permissions',
    JSON.stringify({ canImportConnectors: false, canImportSkills: true }),
  );
});
it('uses a dedicated file picker for authorised personal skill imports', async () => {
  overrides['/api/skills'] = response({ skills: [] });
  overrides['/api/auth/me'] = response({ ...me, canImportSkills: true });
  wire.upload.mockResolvedValue('{"success":true}');
  await client.refresh();
  const [item] = await client.openGroup!('Skills', '');
  await client.configure(item!, 'import');
  expect(wire.upload).toHaveBeenCalledWith('/api/skills/import');
});
it('uses the browser API key header without a bearer prefix', async () => {
  await client.refresh();
  const item = client.getSnapshot().settings.find((row) => row.id === 'new-connector')!;
  overrides['/api/credentials/connector-drafts'] = response({ draftId: 'draft' });
  overrides['/api/connectors/drafts/draft/test'] = response({ success: true });
  await client.configure(item, 'save', {
    name: 'Test',
    url: 'https://example.org/mcp',
    auth: 'key',
    token: 'demo',
  });
  const draft = JSON.parse(
    wire.request.mock.calls.find(([, p]) => p === '/api/credentials/connector-drafts')![2],
  );
  expect(draft.candidate.httpHeaders).toEqual([{ name: 'x-api-key', credentialKey: 'token' }]);
  expect(draft.entries).toEqual({ token: 'demo' });
});

const transcript = '/api/narad/v1/sessions/session-1/snapshot?agentId=helper&limit=40';
function page22(n: number, older: number | null = null) {
  return {
    revision: 7440,
    nextBeforeSessionSequence: older,
    details: [{ messageId: 'row-' + n, reasoning: 'Public rationale', usage: { totalTokens: 14 } }],
    snapshot: {
      sessionId: record.id,
      type: 'messages.snapshot',
      protocolVersion: 'narad/v1',
      snapshotId: 'snapshot-' + n,
      timestamp: record.createdAt,
      coversThroughSessionSequence: 7440,
      messages: [
        {
          messageId: 'row-' + n,
          role: 'assistant',
          sessionSequence: n,
          content: 'Answer ' + n,
          completed: true,
          rootRunId: 'run-' + n,
          timestamp: record.createdAt,
        },
      ],
    },
  };
}

it.each(['assistant', 'user'])('restores a public error when the last saved message is from the %s', async role => {
  const page = page22(7);
  overrides[transcript] = response({
    ...page,
    snapshot: { ...page.snapshot, messages: [{ ...page.snapshot.messages[0], role }] },
    details: [{ ...page.details[0], stage: 'Run failed', failure: 'Tool arguments could not be read.' }],
  });
  await client.refresh();
  await client.open(client.getSnapshot().sessions[0]!);
  expect(client.getSnapshot().messages[0].failure).toBe('Tool arguments could not be read.');
});

it('ranks saved turns by ordinal per run without renaming tools or changing action IDs', async () => {
  const page = page22(7);
  const actions = [
    { id: 'progress:run-7:agent-turn:run-7:10', label: 'Agent turn 10', status: 'completed' },
    { id: 'progress:child:agent-turn:child:65', label: 'Nested agent turn 65', status: 'completed' },
    { id: 'tool:other', label: 'Agent turn 77', status: 'completed' },
    { id: 'progress:run-7:agent-turn:run-7:9', label: 'Agent turn 9', status: 'completed' },
  ];
  overrides[transcript] = response({ ...page, details: [{ ...page.details[0], actions }] });
  await client.refresh();
  await client.open(client.getSnapshot().sessions[0]!);
  const saved = client.getSnapshot().messages[0].actions;
  expect(saved?.map((a) => a.id)).toEqual(actions.map((a) => a.id));
  expect(saved?.map((a) => a.label)).toEqual([
    'Agent turn 2',
    'Nested agent turn 1',
    'Agent turn 77',
    'Agent turn 1',
  ]);
});

it('opens a bounded transcript, loads older messages on demand and continues at the snapshot boundary', async () => {
  overrides[transcript] = response(page22(7100, 7100));
  overrides[transcript + '&beforeSessionSequence=7100&revision=7440'] = response(page22(120));
  await client.refresh();
  await client.open(client.getSnapshot().sessions[0]!);
  expect(client.getSnapshot().messages[0]).toMatchObject({
    text: 'Answer 7100',
    reasoning: 'Public rationale',
    usage: { totalTokens: 14 },
  });
  expect(client.getSnapshot().hasOlder).toBe(true);
  expect(wire.request.mock.calls.some(([, path]) => path.includes('/events?'))).toBe(false);
  const stream = wire.watch.mock.calls.find(([path]) => path.includes('/stream?'))!;
  expect(stream[0]).toContain('afterSessionSequence=7440');
  await client.loadOlder!();
  expect(client.getSnapshot().hasOlder).toBe(false);
  DeviceEventEmitter.emit('KautukaEvent', { streamId: stream[1], data: JSON.stringify(authority(7441)) });
  expect(client.getSnapshot().messages.map((m) => m.text)).toEqual([
    'Answer 120',
    'Answer 7100',
    'Message 7441',
  ]);
});

it('uses only a freshly authorized exact cache match and refuses stale content', async () => {
  wire.readChatCache = jest
    .fn()
    .mockResolvedValue({ revision: '7440', payload: JSON.stringify(page22(7100)) });
  overrides[transcript + '&ifRevision=7440'] = response({ revision: 7440, unchanged: true });
  await client.refresh();
  const session = client.getSnapshot().sessions[0]!;
  await client.open(session);
  expect(client.getSnapshot().messages[0]?.text).toBe('Answer 7100');
  overrides[transcript + '&ifRevision=7440'] = response({ revision: 7441, unchanged: true });
  await client.open(session);
  expect(client.getSnapshot().messages[0]?.text).toBe('Message 1');
  overrides[transcript + '&ifRevision=7440'] = response({}, 401);
  await expect(client.open(session)).rejects.toThrow();
  expect(client.getSnapshot().messages).toEqual([]);
  wire.readChatCache.mockReset();
});

it('recovers an out-of-order frame without poisoning the reducer or applying the same event twice', async () => {
  jest.useFakeTimers();
  try {
    await client.refresh();
    await client.open(client.getSnapshot().sessions[0]!);
    const streams = () => wire.watch.mock.calls.filter(([path]) => path.includes('/stream?'));
    const sendFrame = (n: number) =>
      DeviceEventEmitter.emit('KautukaEvent', {
        streamId: streams().at(-1)![1],
        data: JSON.stringify(authority(n)),
      });
    sendFrame(3);
    await jest.advanceTimersByTimeAsync(200);
    expect(streams().at(-1)![0]).toContain('afterSessionSequence=1');
    for (const n of [2, 3, 3]) sendFrame(n);
    expect(client.getSnapshot().messages.map((m) => m.text)).toEqual(['Message 1', 'Message 2', 'Message 3']);
  } finally {
    unsubscribe();
    jest.useRealTimers();
  }
});

it('rebuilds on a redaction outside the hydrated window instead of keeping a stale page', async () => {
  overrides[transcript] = response(page22(7100, 7100));
  overrides[transcript + '&beforeSessionSequence=7100&revision=7440'] = response(page22(120));
  await client.refresh();
  await client.open(client.getSnapshot().sessions[0]!);
  await client.loadOlder!();
  expect(client.getSnapshot().messages[0]?.text).toBe('Answer 120');
  const stream = wire.watch.mock.calls.find(([path]) => path.includes('/stream?'))!;
  DeviceEventEmitter.emit('KautukaEvent', {
    streamId: stream[1],
    data: JSON.stringify({
      ...authority(7441),
      type: 'message.redacted',
      messageId: 'row-120',
      displayReplacement: 'Removed',
    }),
  });
  expect(client.getSnapshot().messages.some((row) => row.text === 'Answer 120')).toBe(false);
  await new Promise<void>((resolve) => setImmediate(resolve));
  expect(client.getSnapshot().messages[0]?.text).toBe('Message 1');
});

describe('administrator catalog names', () => {
  async function catalog() {
    overrides['/api/settings/providers'] = response({
      providers: [{ id: 'local', type: 'ollama', settings: {} }],
    });
    overrides['/api/settings/provider-types'] = response({
      providerTypes: [{ type: 'ollama', friendlyName: 'Ollama' }],
    });
    const rows = await editors({ ...me, role: 'admin' }, []);
    return {
      provider: rows.find((row) => row.item.id === 'add-provider')!,
      model: rows.find((row) => row.item.id === 'new-model')!,
    };
  }

  it('uses exact tags and refreshes discovery for a different provider', async () => {
    const path = '/api/settings/models/discover';
    overrides[path] = response({ models: [{ id: ' qwen4:35b-a3b-q4_K_M ', displayName: 'Qwen' }] });
    expect(await providerModels('local')).toEqual([{ id: 'qwen4:35b-a3b-q4_K_M', label: 'qwen4:35b-a3b-q4_K_M' }]);
    overrides[path] = response({ models: [] });
    expect(await providerModels('other')).toEqual([]);
    expect(wire.request).toHaveBeenCalledWith('POST', path, JSON.stringify({ providerId: 'other' }));
  });

  it('saves local names separately from the provider type and exact model tag', async () => {
    const { provider, model } = await catalog();
    for (const row of [provider, model])
      expect(row.item.fields).toContainEqual(expect.objectContaining({ id: 'id', required: true }));
    await provider.save('add', { id: ' home ', type: 'ollama' });
    await model.save('add', { id: ' office ', name: ' gemma4:12b ', provider: 'local', reasoning: 'off' });
    const saved = wire.request.mock.calls
      .filter(([, path]) => path.endsWith('/save'))
      .map(([, , body]) => JSON.parse(body));
    expect(saved).toEqual([
      expect.objectContaining({ id: 'home', type: 'ollama' }),
      expect.objectContaining({ id: 'office', modelName: 'gemma4:12b', providerId: 'local', settings: { reasoning: 'off' } }),
    ]);
  });

  it('rejects blank names, duplicate names and unknown providers before sending', async () => {
    const { provider, model } = await catalog();
    for (const id of [' ', ' LOCAL '])
      await expect(provider.save('add', { id, type: 'ollama' })).rejects.toThrow();
    for (const id of ['', 'Model'])
      await expect(model.save('add', { id, provider: 'local', name: 'tag' })).rejects.toThrow();
    await expect(model.save('add', { id: 'new', provider: 'gone', name: 'tag' })).rejects.toThrow();
    expect(wire.request.mock.calls.some(([, path]) => path.endsWith('/save'))).toBe(false);
  });
});
