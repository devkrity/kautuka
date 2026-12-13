/**
 * Memories feature API operations
 */
import { apiClient } from '@/lib/apiClient';
import {
  memoriesBundleSchema,
  memoryPreferencesSchema,
  personalMemoriesSchema,
  type MemoryFact,
  type MemoryPreferences,
  type MemoriesBundle,
} from '../schemas/memorySchema';

export async function fetchMemoriesForAgent(agentId: string): Promise<MemoriesBundle> {
  const response = await apiClient.get(`/memories/agents/${encodeURIComponent(agentId)}`);
  return memoriesBundleSchema.parse(response.data);
}

export async function fetchPersonalMemories(): Promise<MemoriesBundle> {
  const response = await apiClient.get('/memories/personal');
  return { facts: personalMemoriesSchema.parse(response.data), sessions: [] };
}

export async function copyPersonalMemory(agentId: string, factId: string, updatedAt: string): Promise<void> {
  await apiClient.post(
    `/memories/agents/${encodeURIComponent(agentId)}/facts/${encodeURIComponent(factId)}/personal`,
    null,
    { params: { updatedAt } }
  );
}

export async function updatePersonalMemory(
  factId: string,
  patch: Pick<MemoryFact, 'title' | 'content' | 'category' | 'updatedAt'>
): Promise<void> {
  await apiClient.put(`/memories/personal/${encodeURIComponent(factId)}`, patch);
}

export async function deletePersonalMemory(factId: string): Promise<void> {
  await apiClient.delete(`/memories/personal/${encodeURIComponent(factId)}`);
}

function preferencesUrl(agentId: string) {
  return `/memories/agents/${encodeURIComponent(agentId)}/preferences`;
}

export async function getMemoryPreferences(agentId: string): Promise<MemoryPreferences> {
  const response = await apiClient.get(preferencesUrl(agentId));
  return memoryPreferencesSchema.parse(response.data);
}

export async function setMemoryPreferences(
  agentId: string,
  previous: MemoryPreferences,
  next: MemoryPreferences
): Promise<void> {
  const version = [previous.usePersonal, previous.share, previous.consume].map(Number).join('');
  await apiClient.put(preferencesUrl(agentId), next, { headers: { 'If-Match': `"${version}"` } });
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
