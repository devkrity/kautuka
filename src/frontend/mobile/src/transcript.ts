import { readChatCache, writeChatCache } from './chatCache';
import type { Message, Session } from './client';
import { ApiError, request } from './gateway';

type Detail = Pick<Message, 'reasoning' | 'actions' | 'usage' | 'stage' | 'failure'> & { messageId: string };
export type TranscriptPage = {
  revision: number;
  nextBeforeSessionSequence: number | null;
  details: Detail[];
  snapshot: {
    type: 'messages.snapshot';
    sessionId: string;
    coversThroughSessionSequence: number;
    messages: {
      messageId: string;
      completed: boolean;
      sessionSequence: number;
      content: string;
    }[];
  };
};

function valid(page: TranscriptPage, session: Session) {
  const frame = page?.snapshot;
  const next = page?.nextBeforeSessionSequence;
  return (
    frame?.type === 'messages.snapshot' &&
    frame.sessionId === session.id &&
    Number.isSafeInteger(page.revision) &&
    Number.isSafeInteger(frame.coversThroughSessionSequence) &&
    frame.coversThroughSessionSequence >= 0 &&
    frame.coversThroughSessionSequence <= page.revision &&
    Array.isArray(page.details) &&
    Array.isArray(frame.messages) &&
    frame.messages.length <= 40 &&
    frame.messages.every(
      (m) =>
        m.completed === true &&
        typeof m.messageId === 'string' &&
        typeof m.content === 'string' &&
        Number.isSafeInteger(m.sessionSequence) &&
        m.sessionSequence > 0 &&
        m.sessionSequence <= frame.coversThroughSessionSequence,
    ) &&
    (next === null || (Number.isSafeInteger(next) && next > 0 && next === frame.messages[0]?.sessionSequence))
  );
}

export async function recentTranscript(owner: string, session: Session, path: string) {
  const candidate = await readChatCache(owner, session);
  const revision = candidate && /^\d+$/.test(candidate.revision) ? candidate.revision : undefined;
  try {
    const response = await request<TranscriptPage & { unchanged?: boolean }>(
      path + (revision ? '&ifRevision=' + revision : ''),
    );
    if (response.unchanged) {
      if (!candidate || !revision || String(response.revision) !== revision) return;
      try {
        const page: TranscriptPage = JSON.parse(candidate.payload);
        if (valid(page, session) && page.revision === response.revision) return page;
      } catch {
        /* Corrupt caches fall back to authority replay. */
      }
      return;
    }
    if (!valid(response, session)) return;
    // Cache the public projection only. An active run always replays from
    // the completed boundary, even when its revision matches.
    void writeChatCache(owner, session, String(response.revision), JSON.stringify(response));
    return response;
  } catch (error) {
    if (!(error instanceof ApiError) || ![404, 405, 409, 413, 422].includes(error.status)) throw error;
  }
}

export async function olderTranscript(session: Session, path: string, before: number, revision: number) {
  const page = await request<TranscriptPage>(
    path + '&beforeSessionSequence=' + before + '&revision=' + revision,
  );
  if (
    !valid(page, session) ||
    page.revision !== revision ||
    page.snapshot.messages.some((row) => row.sessionSequence >= before)
  )
    throw new Error('History changed');
  return page;
}
