import { collectSessions, createSessionClient, type NaradSessionRecord } from '@devkrity/narad';
import { createClientUuid } from '@/lib/utils';
import { apiClient } from './apiClient';

const directory = createSessionClient({
  baseUrl: '/narad/v1',
  async requestJson(path, body) {
    const response = body ? await apiClient.post(path, body) : await apiClient.get(path);
    return response.data;
  },
});

export type SessionRecord = NaradSessionRecord & { messageCount?: number };

// Keep the host extension, but never treat directory fields as journal messages.
function metadata(record: NaradSessionRecord): SessionRecord {
  const { id, agentId, name, archived, createdAt, updatedAt, activeRootRunId, resumable, availability } = record;
  const item = { id, agentId, name, archived, createdAt, updatedAt, activeRootRunId, resumable, availability };
  if (!('messageCount' in record) || record.messageCount === undefined) return item;
  const { messageCount } = record;
  if (typeof messageCount !== 'number' || !Number.isSafeInteger(messageCount) || messageCount < 0) {
    throw new Error('Invalid session message count.');
  }
  return { ...item, messageCount };
}

export async function naradSession(id: string) {
  return metadata(await directory.getSession(id));
}

export async function newNaradSession(agentId: string, requestId = createClientUuid()) {
  return metadata(await directory.createSession({ agentId, requestId }));
}

export async function naradSessions(agentId?: string, limit?: number) {
  return (await collectSessions(directory, { agentId, limit })).map(metadata);
}
