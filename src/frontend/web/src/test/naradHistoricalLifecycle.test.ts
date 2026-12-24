import { createNaradReducer, NARAD_PROFILE_IDS } from '@devkrity/narad';
import { describe, expect, it } from 'vitest';

import { createNaradSessionBinding } from '../features/chat/kautuka/createNaradSessionBinding';

import { selectTranscriptTurns } from '../features/chat/kautuka/selectors';

const event = (seq: number, type: string, body: Record<string, unknown> = {}) => ({
  type, protocolVersion: 'narad/v1', eventId: `event-${seq}`, timestamp: '2026-10-16T00:00:00Z',
  sessionId: 'session-1', sessionSequence: seq, rootRunId: 'root-1', runId: 'root-1', sequence: seq, ...body,
});
const tool = { toolCallId: 'call-1', toolName: 'invoke_agent_roller', executor: 'backend', args: { message: 'roll 44' } };
const create = () => createNaradReducer({ sessionId: 'session-1', activeProfiles: Object.values(NARAD_PROFILE_IDS) });

describe('historical Gateway lifecycle compatibility', () => {
  it('keeps a failed turn visible on replay without assistant text', () => {
    const reducer = create();
    reducer.apply(event(1, 'run.started', { trigger: 'user' }));
    reducer.apply(event(2, 'message.user.recorded', { messageId: 'q', content: 'Edit', messageScope: 'run' }));
    reducer.apply(event(3, 'message.text.started', { messageId: 'a', role: 'assistant', messageScope: 'run' }));
    reducer.apply(event(4, 'message.text.completed', { messageId: 'a' }));
    reducer.apply(event(5, 'run.error', { code: 'empty_response', message: 'No answer' }));
    expect(selectTranscriptTurns(reducer.getSnapshot())[0]?.failed).toBe(true);
  });

  it('advances authority through a repeated identical open-tool notification', () => {
    const reducer = create();
    reducer.apply(event(1, 'run.started'));
    reducer.apply(event(2, 'tool.call.started', tool));
    const startedAt = reducer.getSnapshot().tools.get('call-1')?.startedAt;
    expect(reducer.apply(event(3, 'tool.call.started', tool)).applied).toBe(true);
    expect(reducer.getSnapshot().tools.size).toBe(1);
    expect(reducer.getSnapshot().tools.get('call-1')?.startedAt).toBe(startedAt);
    expect(reducer.apply(event(4, 'tool.call.finished', { toolCallId: 'call-1', outcome: 'success', response: '44' })).applied).toBe(true);
    expect(reducer.apply(event(5, 'run.finished')).applied).toBe(true);
    expect(reducer.getSnapshot().lastSessionSequence).toBe(5);
    expect(reducer.getSnapshot().sessionGap).toBe(false);
  });
  it('still rejects reuse with different arguments', () => {
    const reducer = create();
    reducer.apply(event(1, 'run.started'));
    reducer.apply(event(2, 'tool.call.started', tool));
    expect(reducer.apply(event(3, 'tool.call.started', { ...tool, args: { message: 'roll 777' } })).error).toBeTruthy();
    expect(reducer.getSnapshot().lastSessionSequence).toBe(2);
  });
  it('still rejects restarting a completed tool', () => {
    const reducer = create();
    reducer.apply(event(1, 'run.started'));
    reducer.apply(event(2, 'tool.call.started', tool));
    expect(reducer.apply(event(3, 'tool.call.finished', { toolCallId: 'call-1', outcome: 'success', response: '44' })).applied).toBe(true);
    expect(reducer.apply(event(4, 'tool.call.started', tool)).error).toBeTruthy();
  });
  it('preserves a finished run when old recovery appended a redundant process-lost error', () => {
    const reducer = create();
    reducer.apply(event(1, 'run.started'));
    reducer.apply(event(2, 'run.finished'));
    expect(reducer.apply(event(3, 'run.error', { code: 'gateway_process_lost', message: 'Restarted' })).applied).toBe(true);
    expect(reducer.getSnapshot().runs.get('root-1')?.state).toBe('finished');
    expect(reducer.getSnapshot().lastSessionSequence).toBe(3);
    expect(reducer.apply(event(4, 'run.error', { code: 'other_error', message: 'Unexpected' })).error).toBeTruthy();
  });
});

describe('recovered parent conversation events', () => {
  it('restores the ordered child story during a catch-up without changing the parent cursor', () => {
    const attach = () => createNaradSessionBinding({
      sessionId: 'session-1',
      activeProfiles: Object.values(NARAD_PROFILE_IDS),
    }).store;
    const projection = (sourceSequence: number, type: string, body: Record<string, unknown> = {}) => ({
      type,
      protocolVersion: 'narad/v1',
      eventId: 'aaatproj:child-' + sourceSequence,
      timestamp: '2026-10-16T00:00:0' + sourceSequence + 'Z',
      sessionId: 'session-1',
      runId: 'child-1',
      rootRunId: 'root-1',
      parentRunId: 'root-1',
      parentToolCallId: 'parent-call',
      sourceEventId: 'child-' + sourceSequence,
      sourceSessionId: 'child-session',
      sourceSessionSequence: sourceSequence,
      ...body,
    });
    const childHistory = [
      projection(1, 'run.started'),
      projection(2, 'tool.call.started', tool),
      projection(3, 'run.paused', { waitId: 'wait-1', reason: 'approval', resumeMode: 'command' }),
      projection(4, 'run.resumed', { waitId: 'wait-1' }),
      projection(5, 'tool.call.finished', { toolCallId: 'call-1', outcome: 'success', response: '44' }),
      projection(6, 'run.finished'),
    ];
    const parentStart = event(1, 'run.started');
    const parentFinish = event(8, 'run.finished', { sequence: 2 });
    const complete = attach();
    expect(complete.apply(parentStart).applied).toBe(true);
    childHistory.forEach((fact, index) => {
      expect(complete.apply({ ...fact, sessionSequence: index + 2 }).applied).toBe(true);
    });
    expect(complete.apply(parentFinish).applied).toBe(true);

    const reconnecting = attach();
    expect(reconnecting.apply(parentStart).applied).toBe(true);
    for (const [index, fact] of [childHistory[0], childHistory[3], childHistory[4], childHistory[5]].entries()) {
      expect(reconnecting.apply({ ...fact, sessionSequence: index + 2 }).applied).toBe(true);
    }
    expect(reconnecting.getSnapshot().tools.has('call-1')).toBe(false);
    for (const [index, fact] of [childHistory[1], childHistory[2]].entries()) {
      expect(reconnecting.apply({ ...fact, sessionSequence: index + 6, projectionRecovered: true }).applied).toBe(true);
    }
    expect(reconnecting.apply(parentFinish).applied).toBe(true);

    const recovered = reconnecting.getSnapshot();
    expect(recovered.runs.get('child-1')?.state).toBe('finished');
    expect(recovered.tools.get('call-1')).toMatchObject({ open: false, response: '44' });
    expect(recovered.tools).toEqual(complete.getSnapshot().tools);
    expect(recovered.runs).toEqual(complete.getSnapshot().runs);
    expect(recovered.lastSessionSequence).toBe(8);
    expect(recovered.sessionGap).toBe(false);
    expect(recovered.resyncRequired).toBe(false);
  });
});
