/**
 * Memories feature API operations
 */
import { apiClient } from '@/lib/apiClient';
import {
  memoriesBundleSchema,
  type MemoriesBundle,
} from '../schemas/memorySchema';

export async function fetchMemoriesForAgent(agentId: string): Promise<MemoriesBundle> {
  const response = await apiClient.get(`/memories/agents/${encodeURIComponent(agentId)}`);
  return memoriesBundleSchema.parse(response.data);
}

export async function setFactSharing(agentId: string, factId: string, shared: boolean): Promise<void> {
  await apiClient.put(
    `/memories/agents/${encodeURIComponent(agentId)}/facts/${encodeURIComponent(factId)}/sharing`,
    null,
    { params: { shared } }
  );
}

export async function deleteFact(factId: string): Promise<void> {
  await apiClient.delete(`/memories/${factId}`);
}

export async function updateFact(
  factId: string,
  patch: { title: string; content: string; category: string }
): Promise<void> {
  await apiClient.patch(`/memories/${factId}`, patch);
}

export async function deleteMemorySession(sessionId: string): Promise<void> {
  await apiClient.delete(`/sessions/${sessionId}`);
}

export async function setChatSharing(sessionId: string, shared: boolean): Promise<void> {
  await apiClient.put(`/sessions/${encodeURIComponent(sessionId)}/history-sharing`, null, { params: { shared } });
}
