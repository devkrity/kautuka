import React from 'react';
import { useNavigate, useSearchParams } from 'react-router-dom';
import {
  useMemoriesPage,
  MemoriesTargetSidebar,
  FactTimeline,
  HelperMemoryPreferences,
  SessionHistory,
} from '@/features/memories';
import { useAgents } from '@/features/settings';
import { Alert } from '@/components/ui/alert';
import { PageIntro } from '@/components/layout/PageIntro';
import { PageState } from '@/components/layout/PageState';

export const MemoriesPage: React.FC = () => {
  const { data: agents = [], isLoading, isError } = useAgents();
  const [params, setParams] = useSearchParams();
  const selectedId = params.get('agentId') || null;
  const helper = agents.find(a => a.id === selectedId);

  function selectHelper(id: string | null) {
    setParams(id ? { agentId: id } : {});
  }

  return (
    <div className="page-shell-fill">
      <PageIntro
        kicker="Memory Workspace"
        title="Memories"
        description="Review your personal memories or choose a helper to manage its notes and sharing."
      />
      <div className="workspace-grid-fill grid-cols-1 lg:grid-cols-[17rem_minmax(0,1fr)]">
        <MemoriesTargetSidebar
          targetList={agents}
          selectedId={selectedId}
          onSelect={selectHelper}
        />
        {selectedId && !helper ? (
          <PageState message={isLoading ? 'Loading helpers…' : isError
            ? 'Couldn’t load your helpers. Reload to try again.'
            : 'This helper is unavailable. Choose another helper or Personal memories.'} />
        ) : (
          <MemoryDetails key={selectedId} selectedId={selectedId} selectedName={helper?.name} />
        )}
      </div>
    </div>
  );
};

function MemoryDetails({ selectedId, selectedName }: { selectedId: string | null; selectedName?: string }) {
  const navigate = useNavigate();
  const {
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
    reload,
    handleEditFact,
    handleSaveFact,
    handleDeleteFact,
    handleDeleteSession,
  } = useMemoriesPage(selectedId);

  return (
    <div className="workspace-scroll space-y-4 pr-1">
      {selectedId !== null && (
        <HelperMemoryPreferences agentId={selectedId} name={selectedName || selectedId} />
      )}
      {(() => {
        if (memoriesLoading) {
          return <PageState message="Loading memories..." minHeightClassName="min-h-48" />;
        }

        if (error) {
          return (
            <Alert variant="destructive">
              {error}
              <button type="button" className="ml-2 underline" onClick={reload}>Retry</button>
            </Alert>
          );
        }

        if (!memoriesData) {
          return null;
        }

        return (
          <>
            {selectedId !== null && !!memoriesData.skippedExtractions?.length && (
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
              personal={selectedId === null}
              copiedFactId={copiedFactId}
              factError={factError}
              onCopyFact={factId => handleSaveFact(factId, true)}
              onReload={reload}
              selectedName={selectedName}
              facts={factsTimeline}
              editingFactId={editingFactId}
              editDraft={editDraft}
              savingFactId={savingFactId}
              deletingFactId={deletingFactId}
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
                if (selectedId === null) return;
                navigate(
                  `/workspace/${encodeURIComponent(selectedId)}?sessionId=${encodeURIComponent(sessionId)}`
                );
              }}
            />

            {selectedId !== null && <SessionHistory
              sessions={memoriesData.sessions}
              expandedSession={expandedSession}
              sharedIds={memoriesData.sharedSessionIds ?? []}
              chatSave={chatSave}
              onReload={reload}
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
            />}

            {factsTimeline.length === 0 && memoriesData.sessions.length > 0 && (
              <div className="workspace-block">
                <p className="text-sm text-muted-foreground">
                  Your helper can still find details in saved chats.
                </p>
              </div>
            )}
          </>
        );
      })()}
    </div>
  );
}
