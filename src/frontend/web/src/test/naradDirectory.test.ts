import { describe, expect, it, vi } from 'vitest';
import { naradSession, naradSessions, newNaradSession } from '@/lib/naradSessions';
import { watchNaradDirectory } from '@/lib/watchNaradDirectory';

const { get, post, stream } = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn(), stream: vi.fn() }));
vi.mock('@/lib/apiClient', () => ({ apiClient: { get, post } }));
vi.mock('@/lib/authenticatedFetch', () => ({ authenticatedFetch: stream }));

const item = {
  id: 'a', agentId: 'agent', name: null, archived: false, createdAt: '2026-01-01',
  updatedAt: '2026-01-02', availability: 'available', activeRootRunId: null, resumable: true,
};
const directory = '/narad/v1/sessions';

describe('Narad session directory', () => {
  it('follows opaque cursors, deduplicates overlapping pages and reads and creates via Narad', async () => {
    get.mockResolvedValueOnce({ data: { sessions: [item], nextCursor: 'opaque' } })
      .mockResolvedValueOnce({ data: { sessions: [item, { ...item, id: 'b' }], nextCursor: null } })
      .mockResolvedValueOnce({ data: item });
    expect((await naradSessions('agent')).map(s => s.id)).toEqual(['a', 'b']);
    expect(get).toHaveBeenNthCalledWith(2, directory + '?agentId=agent&cursor=opaque&limit=200');
    expect(await naradSession('a')).toEqual(item);
    expect(get).toHaveBeenLastCalledWith(directory + '/a');
    post.mockResolvedValueOnce({ data: item });
    expect(await newNaradSession('agent', crypto.randomUUID())).toEqual(item);
    expect(post).toHaveBeenCalledWith(directory, { agentId: 'agent', requestId: expect.any(String) });
  });
  it('preserves identity after an uncertain create and ignores journal-like host extensions', async () => {
    const requestId = crypto.randomUUID();
    post.mockRejectedValueOnce(new Error('lost acknowledgement'))
      .mockResolvedValueOnce({ data: { ...item, messageCount: 4, messages: ['ignored'] } });
    await expect(newNaradSession('agent', requestId)).rejects.toThrow('lost acknowledgement');
    expect(await newNaradSession('agent', requestId)).toEqual({ ...item, messageCount: 4 });
    expect(post.mock.calls.slice(-2)).toEqual(Array(2).fill([directory, { agentId: 'agent', requestId }]));
  });
  it('rejects a cursor loop', async () => {
    get.mockResolvedValue({ data: { sessions: [item], nextCursor: 'again' } });
    await expect(naradSessions()).rejects.toThrow('repeated cursor');
  });
  it('coalesces fragmented events and reconnects using the workspace revision', async () => {
    vi.useFakeTimers();
    try {
      stream.mockResolvedValueOnce(new Response('data: {"revision":11}\n\ndata: {"revision":12}\n\n'))
        .mockResolvedValueOnce(new Response(null, { status: 403 }));
      const refresh = vi.fn();
      const stop = watchNaradDirectory(refresh);
      await vi.advanceTimersByTimeAsync(1200);
      expect(refresh).toHaveBeenCalledTimes(1);
      expect(stream.mock.calls[1][0]).toContain('afterRevision=12');
      stop();
      expect(stream.mock.calls[0][1]).toMatchObject({ signal: { aborted: true } });
    } finally {
      vi.useRealTimers();
    }
  });
});
