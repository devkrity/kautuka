export const NARAD_PROGRESS_CATEGORY_AGENT_TURN = 'agent.turn';

type ProgressLabel = {
  category?: string;
  progressId?: string;
  label?: string;
};

/** Use the saved ordinal for order and the position within each run for display. */
export function buildReplyTurnLabels(
  progress: Iterable<ProgressLabel>,
  rootRunId: string,
): ReadonlyMap<string, string> {
  const turnsByRun = new Map<string, Map<string, bigint>>();
  for (const entry of progress) {
    if (entry.category !== NARAD_PROGRESS_CATEGORY_AGENT_TURN || !entry.progressId) continue;
    if (entry.label && !/^(?:Nested agent|Agent) turn \d+$/u.test(entry.label.trim())) continue;

    const [, runId, ordinal] = /^agent-turn:(.+):([1-9]\d*)$/u.exec(entry.progressId) ?? [];
    if (!runId || !ordinal) continue;
    let turns = turnsByRun.get(runId);
    if (!turns) {
      turns = new Map();
      turnsByRun.set(runId, turns);
    }
    turns.set(entry.progressId, BigInt(ordinal));
  }

  const labels = new Map<string, string>();
  for (const [runId, turns] of turnsByRun) {
    const prefix = runId === rootRunId ? 'Agent turn' : 'Nested agent turn';
    [...turns].sort(([, left], [, right]) => (left < right ? -1 : left > right ? 1 : 0))
      .forEach(([progressId], index) => labels.set(progressId, `${prefix} ${index + 1}`));
  }
  return labels;
}
