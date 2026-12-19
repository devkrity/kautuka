import type { Session } from './client';
import { native } from './gateway';

type Chat = Pick<Session, 'id' | 'agentId'>;
type Candidate = { revision: string; payload: string };
const maxLength = 512 * 1024;

function identifier(value: unknown): value is string {
  return typeof value === 'string' && value.length > 0 && value.length <= 512 && value.trim() === value;
}

function valid(owner: string, session: Chat) {
  return identifier(owner) && identifier(session.agentId) && identifier(session.id);
}

// This is an unverified candidate. Only its revision may be used until a fresh
// authorized snapshot response for the same account, agent and session confirms it.
export async function readChatCache(owner: string, session: Chat): Promise<Candidate | undefined> {
  if (!valid(owner, session)) return;
  try {
    const result = await native.readChatCache(owner, session.agentId, session.id);
    if (
      result &&
      identifier(result.revision) &&
      typeof result.payload === 'string' &&
      result.payload.length > 0 &&
      result.payload.length <= maxLength
    )
      return { revision: result.revision, payload: result.payload };
  } catch {
    // A missing key, unavailable native module or corrupt file is a cache miss.
  }
}

// The caller supplies only the public, validated Narad snapshot. Never pass the
// application snapshot, credentials, local drafts, or transport frames here.
export async function writeChatCache(
  owner: string,
  session: Chat,
  revision: string,
  payload: string,
): Promise<void> {
  if (
    !valid(owner, session) ||
    !identifier(revision) ||
    typeof payload !== 'string' ||
    !payload.length ||
    payload.length > maxLength
  )
    return;
  try {
    await native.writeChatCache(owner, session.agentId, session.id, revision, payload);
  } catch {
    // The Gateway remains authoritative. Never fall back to plaintext storage.
  }
}
