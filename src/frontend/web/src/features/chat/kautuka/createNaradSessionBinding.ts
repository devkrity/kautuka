import {
  createNaradReducer,
  createExternalStore,
  type NaradClientStore,
  type NaradReducer,
  type CreateNaradReducerOptions,
  type ReducerApplyResult,
} from '@devkrity/narad';
import type { NaradExternalStore, NaradSessionSnapshot } from '@devkrity/narad';

import { compareChildProjections, isChildProjection, type ChildProjection } from './childProjections';

export function createNaradSessionBinding(options: CreateNaradReducerOptions): Readonly<{
  reducer: NaradReducer;
  store: NaradClientStore;
}> {
  const reducer = createNaradReducer(options);
  const store = createExternalStore(() => reducer.getSnapshot()) as NaradExternalStore<NaradSessionSnapshot> & {
    publish(next: NaradSessionSnapshot): void;
  };
  let lastSnapshot = reducer.getSnapshot();

  const childFacts = new Map<string, ChildProjection[]>();
  const repairedChildren = new Map<string, NaradSessionSnapshot>();

  function recordChildProjection(event: ChildProjection): void {
    const facts = childFacts.get(event.runId) ?? [];
    facts.push(event);
    childFacts.set(event.runId, facts);
    if (event.projectionRecovered !== true && !repairedChildren.has(event.runId)) return;

    // The journal cursor stays in append order. Fold only this child's facts in source order
    // so a recovered start or pause cannot undo an already visible finish or resolution.
    const child = createNaradReducer({ ...options, activeProfiles: reducer.getSnapshot().activeProfiles });
    const ordered = [...facts].sort(compareChildProjections);
    ordered.forEach((fact, index) => child.apply({ ...fact, sessionSequence: index + 1 }));
    repairedChildren.set(event.runId, child.getSnapshot());
  }

  function withRepairedChildren(snapshot: NaradSessionSnapshot): NaradSessionSnapshot {
    if (repairedChildren.size === 0) return snapshot;

    const runs = new Map(snapshot.runs);
    const tools = new Map([...snapshot.tools].filter(([, tool]) => !repairedChildren.has(tool.runId)));
    const interrupts = new Map([...snapshot.interrupts].filter(([, interrupt]) => interrupt.runId === undefined || !repairedChildren.has(interrupt.runId)));
    const progressByRun = new Map(snapshot.progressByRun);
    for (const [runId, child] of repairedChildren) {
      for (const [id, run] of child.runs) runs.set(id, run);
      for (const [id, tool] of child.tools) tools.set(id, tool);
      for (const [id, interrupt] of child.interrupts) interrupts.set(id, interrupt);
      const progress = child.progressByRun.get(runId);
      if (progress) progressByRun.set(runId, progress);
    }
    return { ...snapshot, runs, tools, interrupts, progressByRun };
  }

  function publishIfChanged(result: ReducerApplyResult): void {
    const nextSnapshot = reducer.getSnapshot();
    const changed =
      result.applied ||
      result.gap ||
      result.resyncRequired ||
      (result.error ?? null) !== (lastSnapshot.lastError ?? null) ||
      nextSnapshot.sessionGap !== lastSnapshot.sessionGap ||
      nextSnapshot.resyncRequired !== lastSnapshot.resyncRequired;
    if (changed && !Object.is(nextSnapshot, lastSnapshot)) {
      store.publish(withRepairedChildren(nextSnapshot));
      lastSnapshot = nextSnapshot;
    }
  }

  const clientStore: NaradClientStore = {
    subscribe: store.subscribe.bind(store),
    getSnapshot: store.getSnapshot.bind(store),
    apply(value: unknown) {
      const result = reducer.apply(value);
      if (result.duplicate) {
        return result;
      }
      if (result.applied && isChildProjection(value)) {
        recordChildProjection(value);
      }
      publishIfChanged(result);
      return result;
    },
    clearSessionGap() {
      reducer.clearSessionGap();
      publishIfChanged({ applied: true, duplicate: false, gap: false, resyncRequired: false });
    },
    clearResyncRequired() {
      reducer.clearResyncRequired();
      publishIfChanged({ applied: true, duplicate: false, gap: false, resyncRequired: false });
    },
    setActiveProfiles(profiles) {
      reducer.setActiveProfiles(profiles);
      publishIfChanged({ applied: true, duplicate: false, gap: false, resyncRequired: false });
    },
  };

  return { reducer, store: clientStore };
}
