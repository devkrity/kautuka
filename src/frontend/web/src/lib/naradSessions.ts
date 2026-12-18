import { createClientUuid } from '@/lib/utils';
import { apiClient } from './apiClient';
import { z } from 'zod';

// HTTP binding of narad.sessions/v1. The directory never returns conversation bodies.
const directory = '/narad/v1/sessions';
const record = z.object({
  id: z.string().min(1),
  agentId: z.string().min(1),
  name: z.string().nullable(),
  archived: z.boolean(),
  createdAt: z.string(),
  updatedAt: z.string(),
  activeRootRunId: z.string().nullable(),
  resumable: z.boolean(),
  availability: z.enum(['available', 'unavailable']),
  messageCount: z.number().int().nonnegative().optional(),
});
const page = z.object({ sessions: z.array(record), nextCursor: z.string().min(1).nullable() });
export type SessionRecord = z.infer<typeof record>;

export async function naradSession(id: string) {
  const response = await apiClient.get(`${directory}/${encodeURIComponent(id)}`);
  return record.parse(response.data);
}

export async function newNaradSession(agentId: string, requestId = createClientUuid()) {
  const response = await apiClient.post(directory, { agentId, requestId });
  return record.parse(response.data);
}

export async function naradSessions(agentId?: string, limit?: number) {
  const sessions = new Map<string, SessionRecord>();
  const seen = new Set<string>();
  let cursor: string | undefined;
  do {
    const response = await apiClient.get(directory, {
      params: { agentId, limit: Math.min(limit ?? 200, 200), cursor },
    });
    const result = page.parse(response.data);
    for (const item of result.sessions) {
      if (!sessions.has(item.id)) sessions.set(item.id, item);
      if (limit && sessions.size >= limit) return Array.from(sessions.values());
    }
    cursor = result.nextCursor ?? undefined;
    if (cursor && seen.has(cursor)) throw new Error('The session directory returned a repeated cursor.');
    if (cursor) seen.add(cursor);
  } while (cursor);
  return Array.from(sessions.values());
}
