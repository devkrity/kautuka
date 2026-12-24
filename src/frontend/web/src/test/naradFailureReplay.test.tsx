import React from 'react';
import { render } from '@testing-library/react';
import { expect, it, vi } from 'vitest';
import { KautukaNaradProvider, useKautukaNaradContext, useKautukaNaradSnapshot } from '../features/chat/kautuka/KautukaNaradProvider';
import { selectTranscriptTurns } from '../features/chat/kautuka/selectors';

const reason = 'Ollama could not read the tool arguments.';
const event = (sequence: number, type: string, fields: Record<string, string>) => ({
  protocolVersion: 'narad/v1', sessionId: 'session-1', rootRunId: 'root', runId: 'root',
  eventId: String(sequence), timestamp: '2026-10-16T00:00:00Z', sessionSequence: sequence, sequence, type, ...fields,
});

vi.mock('@/lib/authenticatedFetch', () => ({
  authenticatedFetch: async (url: string, { signal }: RequestInit) => {
    const path = new URL(url, 'http://localhost');
    if (path.pathname.endsWith('/capabilities')) return Response.json({
      activeProfiles: path.searchParams.get('claimedProfiles')?.split(','), currentSessionSequence: 3,
    });
    if (path.pathname.endsWith('/events')) return Response.json({
      events: [
        event(1, 'run.started', { trigger: 'user' }),
        event(2, 'message.user.recorded', { messageId: 'question', content: 'Edit', messageScope: 'run' }),
        event(3, 'run.error', { code: 'invalid_tool_arguments', message: reason }),
      ],
      nextSessionSequence: null,
    });
    if (path.pathname.endsWith('/stream')) return new Promise<Response>((_, reject) => {
      signal?.addEventListener('abort', () => reject(new DOMException('Cancelled', 'AbortError')), { once: true });
    });
    throw new Error('Unexpected request');
  },
}));

function Probe() {
  const { failures } = useKautukaNaradContext();
  const turn = selectTranscriptTurns(useKautukaNaradSnapshot())[0];
  return turn?.failed ? <div role="alert">{failures.get(turn.rootRunId ?? '')}</div> : null;
}

it('replays the failure explanation on a cold browser attach without an assistant message', async () => {
  const view = render(<KautukaNaradProvider agentId="agent-1" sessionId="session-1"><Probe /></KautukaNaradProvider>);
  expect((await view.findByRole('alert')).textContent).toBe(reason);
  view.unmount();
});
