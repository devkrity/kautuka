import React from 'react';
import { useNavigate } from 'react-router-dom';
import {
  useMemoriesPage,
  MemoriesTargetSidebar,
  FactTimeline,
  SessionHistory,
} from '@/features/memories';
import { useAgents } from '@/features/settings';
import { Alert } from '@/components/ui/alert';
import { PageIntro } from '@/components/layout/PageIntro';
import { PageState } from '@/components/layout/PageState';

export const MemoriesPage: React.FC = () => {
  const { data: agents = [], isLoading: agentsLoading } = useAgents();
  const loading = agentsLoading;
  const navigate = useNavigate();

  const {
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
  } = useMemoriesPage();

  const targetList = agents.map((a) => ({ id: a.id, name: a.name }));
  const selectedName = agents.find((a) => a.id === selectedId)?.name;

  return (
    <div className="page-shell-fill">
      <PageIntro
        kicker="Memory Workspace"
        title="Memories"
        description="See what each helper remembers. In chat, say 'Remember that…' to save a fact, or 'Remember this' after a lookup."
      />

      <div className="workspace-grid-fill grid-cols-1 lg:grid-cols-[17rem_minmax(0,1fr)]">
        <MemoriesTargetSidebar
          targetList={targetList}
          selectedId={selectedId}
          onSelect={handleSelect}
        />

        <div className="workspace-scroll space-y-4 pr-1">
          {(() => {
            if (selectedId == null) {
              return (
                <PageState
                  message="Select an agent to view memories"
                  minHeightClassName="min-h-48"
                />
              );
            }

            if (memoriesLoading) {
              return <PageState message="Loading memories..." minHeightClassName="min-h-48" />;
            }

            if (error) {
              return (
                <Alert variant="destructive">
                  {error}
                </Alert>
              );
            }

            if (!memoriesData) {
              return null;
            }

            return (
              <>
                {!!memoriesData.skippedExtractions?.length && (
                  <Alert>
                    <p>After you deleted a note, this helper skipped older suggestions to keep it from coming back. Open the conversation to review them.</p>
                    <ul>
                      {memoriesData.skippedExtractions.map(({ sessionId, count }) => {
                        const session = memoriesData.sessions.find(item => item.id === sessionId);
                        return (
                          <li key={sessionId ?? 'unknown'}>
                            {count} {count === 1 ? 'note' : 'notes'} · {session ? (
                              <button type="button" className="underline" onClick={() =>
                                navigate(`/workspace/${encodeURIComponent(selectedId)}?sessionId=${encodeURIComponent(session.id)}`)
                              }>{session.title || 'Open conversation'}</button>
                            ) : 'Source conversation unavailable'}
                          </li>
                        );
                      })}
                    </ul>
                  </Alert>
                )}
                <FactTimeline
                  selectedName={selectedName}
                  facts={factsTimeline}
                  editingFactId={editingFactId}
                  editDraft={editDraft}
                  savingFactId={savingFactId}
                  deletingFactId={deletingFactId}
                  sharingFactId={sharingFactId}
                  shareErrorFactId={shareErrorFactId}
                  onShareFact={handleShareFact}
                  sessionIdSet={sessionIdSet}
                  onEditDraftChange={setEditDraft}
                  onStartEdit={(fact) =>
                    handleEditFact(fact.key, fact.title, fact.summary, fact.category)
                  }
                  onCancelEdit={() => {
                    setEditingFactId(null);
                    setEditDraft(null);
                  }}
                  onSaveFact={(factId) => handleSaveFact(factId)}
                  onDeleteFact={(factId) => handleDeleteFact(factId)}
                  onOpenSession={(sessionId) => {
                    navigate(
                      `/workspace/${encodeURIComponent(selectedId)}?sessionId=${encodeURIComponent(sessionId)}`
                    );
                  }}
                />

                <SessionHistory
                  sessions={memoriesData.sessions}
                  expandedSession={expandedSession}
                  sharedIds={memoriesData.sharedSessionIds ?? []}
                  savingShare={savingShare}
                  onShare={handleShare}
                  deletingSessionId={deletingSessionId}
                  onToggle={(sessionId) =>
                    setExpandedSession(expandedSession === sessionId ? null : sessionId)
                  }
                  onOpen={(sessionId) =>
                    navigate(
                      `/workspace/${encodeURIComponent(selectedId)}?sessionId=${encodeURIComponent(sessionId)}`
                    )
                  }
                  onDelete={(sessionId) => handleDeleteSession(sessionId)}
                />

                {factsTimeline.length === 0 && memoriesData.sessions.length > 0 && (
                  <div className="workspace-block">
                    <p className="text-sm text-muted-foreground">
                      No saved facts yet. Your helper can still find details in retained chats.
                    </p>
                  </div>
                )}
              </>
            );
          })()}
        </div>
      </div>
    </div>
  );
};
