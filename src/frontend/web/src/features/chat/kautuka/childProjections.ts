export type ChildProjection = Record<string, unknown> & {
  runId: string;
  sourceEventId: string;
  sourceSessionSequence: number;
};

export function isChildProjection(value: unknown): value is ChildProjection {
  if (typeof value !== 'object' || value === null) return false;
  const event = value as Record<string, unknown>;
  return typeof event.runId === 'string'
    && typeof event.sourceEventId === 'string'
    && typeof event.sourceSessionSequence === 'number';
}

export function compareChildProjections(left: ChildProjection, right: ChildProjection): number {
  return left.sourceSessionSequence - right.sourceSessionSequence;
}

export function orderRepairedChildProjections<T>(events: readonly T[]): readonly T[] {
  if (!events.some((event) => isChildProjection(event) && event.projectionRecovered === true)) return events;

  const byRun = new Map<string, { index: number; event: T & ChildProjection }[]>();
  events.forEach((event, index) => {
    if (!isChildProjection(event)) return;
    const child = byRun.get(event.runId) ?? [];
    child.push({ index, event });
    byRun.set(event.runId, child);
  });

  const ordered = [...events];
  for (const child of byRun.values()) {
    if (!child.some(({ event }) => event.projectionRecovered === true)) continue;
    const sourceOrder = child.map(({ event }) => event).sort(compareChildProjections);
    child.forEach(({ index }, offset) => {
      ordered[index] = sourceOrder[offset]!;
    });
  }
  return ordered;
}
