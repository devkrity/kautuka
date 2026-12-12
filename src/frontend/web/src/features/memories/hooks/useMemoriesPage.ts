import { setChatSharing, setFactSharing } from '../api/memories';
import { useRef, useState } from 'react';
import {
  deleteFact,
  deleteMemorySession,
  fetchMemoriesForAgent,
  updateFact,
  type MemoriesBundle,
} from '@/features/memories';
import { parseApiTimestamp } from '@/lib/utils';

export function useMemoriesPage() {
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [memoriesData, setMemoriesData] = useState<MemoriesBundle | null>(null);
  const [expandedSession, setExpandedSession] = useState<string | null>(null);
  const [memoriesLoading, setMemoriesLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const loadVersion = useRef(0);
  const [sharingFactId, setSharingFactId] = useState<string | null>(null);
  const [shareErrorFactId, setShareErrorFactId] = useState<string | null>(null);

  const [editingFactId, setEditingFactId] = useState<string | null>(null);
  const [editDraft, setEditDraft] = useState<{
    title: string;
    content: string;
    category: string;
  } | null>(null);
  const [savingFactId, setSavingFactId] = useState<string | null>(null);
  const [deletingFactId, setDeletingFactId] = useState<string | null>(null);
  const [deletingSessionId, setDeletingSessionId] = useState<string | null>(null);

  const loadMemories = async (id: string) => {
    const version = ++loadVersion.current;
    setMemoriesLoading(true);
    setShareErrorFactId(null);
    setSharingFactId(null);
    setMemoriesData(null);
    setExpandedSession(null);
    setEditingFactId(null);
    setEditDraft(null);

    try {
      const data = await fetchMemoriesForAgent(id);
      if (version === loadVersion.current) setMemoriesData(data);
    } catch (e) {
      if (version === loadVersion.current) {
        setError(e instanceof Error ? e.message : 'Failed to load memories');
      }
    } finally {
      if (version === loadVersion.current) setMemoriesLoading(false);
    }
  };

  const handleSelect = (id: string) => {
    setSelectedId(id);
    setError(null);
    void loadMemories(id);
  };

  const handleEditFact = (factId: string, title: string, content: string, category: string) => {
    setEditingFactId(factId);
    setEditDraft({ title, content, category });
  };

  const handleSaveFact = async (factId: string) => {
    if (!editDraft) return;
    const version = loadVersion.current;
    setSavingFactId(factId);
    try {
      await updateFact(factId, editDraft);
      if (version !== loadVersion.current) return;
      setEditingFactId(null);
      setEditDraft(null);
      if (selectedId) void loadMemories(selectedId);
    } finally {
      setSavingFactId(null);
    }
  };

  const handleShareFact = async (factId: string, shared: boolean) => {
    if (!selectedId || sharingFactId !== null) return;
    const version = loadVersion.current;
    setSharingFactId(factId);
    setShareErrorFactId(null);
    try {
      await setFactSharing(selectedId, factId, shared);
      if (version !== loadVersion.current) return;
      setMemoriesData(prev => {
        if (!prev?.facts.some(fact => fact.id === factId)) return prev;
        const ids = new Set(prev.sharedFactIds);
        if (shared) ids.add(factId);
        else ids.delete(factId);
        return { ...prev, sharedFactIds: [...ids] };
      });
    } catch {
      if (version === loadVersion.current) setShareErrorFactId(factId);
    } finally {
      if (version === loadVersion.current) setSharingFactId(null);
    }
  };

  const handleDeleteFact = async (factId: string) => {
    setDeletingFactId(factId);
    try {
      await deleteFact(factId);
      setMemoriesData((prev) =>
        prev ? { ...prev, facts: prev.facts.filter((f) => f.id !== factId) } : prev
      );
    } finally {
      setDeletingFactId(null);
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

  const [savingShare, setSavingShare] = useState<string | null>(null);
  const handleShare = async (sessionId: string, shared: boolean) => {
    setSavingShare(sessionId);
    try {
      await setChatSharing(sessionId, shared);
      setMemoriesData(prev => {
        if (!prev?.sessions.some(s => s.id === sessionId)) return prev;
        const ids = new Set(prev.sharedSessionIds);
        if (shared) ids.add(sessionId);
        else ids.delete(sessionId);
        return { ...prev, sharedSessionIds: [...ids] };
      });
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Could not update sharing.');
    } finally {
      setSavingShare(null);
    }
  };

  const sharedFacts = new Set(memoriesData?.sharedFactIds);
  const factsTimeline = (memoriesData?.facts ?? []).map((fact) => {
    const summary = fact.content;

    return {
      key: fact.id,
      id: fact.id,
      shared: sharedFacts.has(fact.id),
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
    selectedId,
    memoriesData,
    expandedSession,
    memoriesLoading,
    error,
    editingFactId,
    editDraft,
    savingFactId,
    deletingFactId,
    deletingSessionId,
    savingShare,
    handleShare,
    sharingFactId,
    shareErrorFactId,
    handleShareFact,
    factsTimeline,
    sessionIdSet,
    setExpandedSession,
    setEditDraft,
    setEditingFactId,
    handleSelect,
    handleEditFact,
    handleSaveFact,
    handleDeleteFact,
    handleDeleteSession,
  };
}
