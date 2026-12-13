import { useEffect, useRef, useState } from 'react';
import { isAxiosError } from 'axios';
import {
  copyPersonalMemory,
  deleteFact,
  deleteMemorySession,
  deletePersonalMemory,
  fetchMemoriesForAgent,
  fetchPersonalMemories,
  setChatSharing,
  updateFact,
  updatePersonalMemory,
} from '../api/memories';
import type { MemoriesBundle } from '../schemas/memorySchema';
import { parseApiTimestamp } from '@/lib/utils';

export function useMemoriesPage(selectedId: string | null) {
  const [memoriesData, setMemoriesData] = useState<MemoriesBundle | null>(null);
  const [expandedSession, setExpandedSession] = useState<string | null>(null);
  const [memoriesLoading, setMemoriesLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const loadVersion = useRef(0);
  const [copiedFactId, setCopiedFactId] = useState<string | null>(null);
  const [factError, setFactError] = useState<{ id: string; message: string } | null>(null);

  const [editingFactId, setEditingFactId] = useState<string | null>(null);
  const [editDraft, setEditDraft] = useState<{
    title: string;
    content: string;
    category: string;
  } | null>(null);
  const [savingFactId, setSavingFactId] = useState<string | null>(null);
  const [deletingFactId, setDeletingFactId] = useState<string | null>(null);
  const [deletingSessionId, setDeletingSessionId] = useState<string | null>(null);

  const loadMemories = async (id: string | null) => {
    const version = ++loadVersion.current;
    setMemoriesLoading(true);
    setError(null);
    setFactError(null);
    setCopiedFactId(null);
    setChatSave(null);
    setSavingFactId(null);
    setDeletingFactId(null);
    setMemoriesData(null);
    setExpandedSession(null);
    setEditingFactId(null);
    setEditDraft(null);

    try {
      const data = await (id === null ? fetchPersonalMemories() : fetchMemoriesForAgent(id));
      if (version === loadVersion.current) setMemoriesData(data);
    } catch (e) {
      if (version === loadVersion.current) {
        setError(id === null ? 'Couldn’t load your personal memories.' :
          e instanceof Error ? e.message : 'Failed to load memories');
      }
    } finally {
      if (version === loadVersion.current) setMemoriesLoading(false);
    }
  };

  useEffect(() => {
    void loadMemories(selectedId);
    return () => { loadVersion.current++; };
  }, [selectedId]);

  const handleEditFact = (factId: string, title: string, content: string, category: string) => {
    setFactError(null);
    setEditingFactId(factId);
    setEditDraft({ title, content, category });
  };

  const handleSaveFact = async (factId: string, copy = false) => {
    // Keep the original timestamp string. A Date round trip loses sub-millisecond precision.
    const fact = memoriesData?.facts.find(item => item.id === factId);
    if (!fact || savingFactId !== null) return;
    const version = loadVersion.current;
    setFactError(null);
    setSavingFactId(factId);
    try {
      if (copy && selectedId !== null) {
        await copyPersonalMemory(selectedId, factId, fact.updatedAt);
        if (version === loadVersion.current) setCopiedFactId(factId);
      } else if (editDraft && editingFactId === factId) {
        // Explicit saves use the whole note as their title. Avoid keeping the old value searchable.
        const patch = fact.title === fact.content && editDraft.title === fact.title
          ? { ...editDraft, title: editDraft.content }
          : editDraft;
        if (selectedId === null) await updatePersonalMemory(factId, { ...patch, updatedAt: fact.updatedAt });
        else await updateFact(factId, patch);
        if (version === loadVersion.current) void loadMemories(selectedId);
      }
    } catch (e) {
      if (version === loadVersion.current) {
        const conflict = copy
          ? 'This note changed or is already in your personal memories. Reload to check.'
          : 'This memory changed. Reload to review the latest version before saving.';
        setFactError({
          id: factId,
          message: isAxiosError(e) && e.response?.status === 409
            ? conflict : 'Couldn’t save this memory. Try again.',
        });
      }
    } finally {
      if (version === loadVersion.current) setSavingFactId(null);
    }
  };

  const handleDeleteFact = async (factId: string) => {
    const version = loadVersion.current;
    if (selectedId === null && !globalThis.confirm(
      'Delete this personal copy? Other notes and earlier replies will stay as they are.'
    )) return;
    setFactError(null);
    setDeletingFactId(factId);
    try {
      if (selectedId === null) await deletePersonalMemory(factId);
      else await deleteFact(factId);
      if (version !== loadVersion.current) return;
      setMemoriesData((prev) =>
        prev ? { ...prev, facts: prev.facts.filter((f) => f.id !== factId) } : prev
      );
    } catch {
      if (version === loadVersion.current) setFactError({ id: factId, message: 'Couldn’t delete this memory. Try again.' });
    } finally {
      if (version === loadVersion.current) setDeletingFactId(null);
    }
  };

  const handleDeleteSession = async (sessionId: string) => {
    setDeletingSessionId(sessionId);
    try {
      await deleteMemorySession(sessionId);
      setMemoriesData((prev) =>
        prev ? { ...prev, sessions: prev.sessions.filter((s) => s.id !== sessionId) } : prev
      );
      if (expandedSession === sessionId) setExpandedSession(null);
    } finally {
      setDeletingSessionId(null);
    }
  };

  const [chatSave, setChatSave] = useState<{
    id: string; status: 'saving' | 'saved' | 'error';
  } | null>(null);
  const handleShare = async (sessionId: string, shared: boolean) => {
    setChatSave({ id: sessionId, status: 'saving' });
    try {
      await setChatSharing(sessionId, shared);
      setMemoriesData(prev => {
        if (!prev?.sessions.some(s => s.id === sessionId)) return prev;
        const ids = new Set(prev.sharedSessionIds);
        if (shared) ids.add(sessionId);
        else ids.delete(sessionId);
        return { ...prev, sharedSessionIds: [...ids] };
      });
      setChatSave({ id: sessionId, status: 'saved' });
    } catch {
      setChatSave({ id: sessionId, status: 'error' });
    }
  };

  const factsTimeline = (memoriesData?.facts ?? []).map((fact) => {
    const summary = fact.content;

    return {
      key: fact.id,
      id: fact.id,
      title: fact.title,
      summary,
      category: fact.category,
      source: fact.source,
      confidence: fact.confidence,
      updatedAt: parseApiTimestamp(fact.updatedAt),
      sessionId: fact.sessionId ?? null,
    };
  });

  const sessionIdSet = new Set((memoriesData?.sessions ?? []).map((s) => s.id));

  return {
    memoriesData,
    expandedSession,
    memoriesLoading,
    error,
    editingFactId,
    editDraft,
    savingFactId,
    deletingFactId,
    deletingSessionId,
    chatSave,
    handleShare,
    copiedFactId,
    factError,
    factsTimeline,
    sessionIdSet,
    setExpandedSession,
    setEditDraft,
    setEditingFactId,
    reload: () => void loadMemories(selectedId),
    handleEditFact,
    handleSaveFact,
    handleDeleteFact,
    handleDeleteSession,
  };
}
