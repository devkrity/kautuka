import { olderTranscript, recentTranscript, type TranscriptPage } from './transcript';
import { DeviceEventEmitter } from 'react-native';
import {
  createNaradReducer,
  classifyWireRecord,
  NARAD_PROFILE_IDS,
  setNaradClientDebugEnabled,
} from '@devkrity/narad';
import type { Action, Message, Session } from './client';
import { enc, narad, native, request } from './gateway';

// Never record conversation frames in Android logs.
setNaradClientDebugEnabled(false);

export function watch(path: string, consume: (event: unknown) => void, ended: () => void) {
  // Gateway sends a heartbeat every 15 seconds. A suspended or half-open
  // connection can otherwise look live forever, even after a network change.
  const silence = 45000;
  let lastActivity = Date.now();
  let timer = setTimeout(check, silence);
  function check() {
    const remaining = silence - (Date.now() - lastActivity);
    if (!active) return;
    if (remaining > 0) {
      timer = setTimeout(check, Math.min(remaining, silence));
      return;
    }
    stop();
    ended();
  }
  let active = true;
  let streamId: string | undefined;
  const subscription = DeviceEventEmitter.addListener(
    'KautukaEvent',
    (frame: { streamId: string; data: string }) => {
      if (!active || !streamId || frame.streamId !== streamId) return;
      try {
        const event = JSON.parse(frame.data);
        lastActivity = Date.now();
        if (event?.type === 'server.error') throw new Error('Stream interrupted');
        if (event?.type !== 'server.heartbeat') consume(event);
      } catch {
        stop();
        ended();
      }
    },
  );
  function stop() {
    active = false;
    clearTimeout(timer);
    subscription.remove();
    if (streamId) native.stop(streamId);
    streamId = undefined;
  }
  void native
    .requestId()
    .then(async (id) => {
      if (!active) return;
      streamId = id;
      await native.watch(path, id);
    })
    .catch(() => {})
    .finally(() => {
      if (!active) return;
      stop();
      ended();
    });
  return stop;
}

// Live progress and saved transcript details use the same action IDs. As in
// the browser, rank durable ordinals within each run without changing IDs.
function replyActions(actions: Action[]): Action[] {
  const runs = new Map<string, { index: number; ordinal: string; prefix: string }[]>();
  actions.forEach(({ id, label }, index) => {
    const prefix = /^(Agent turn|Nested agent turn) \d+$/.exec(label)?.[1];
    if (!prefix) return;
    const match = /^progress:(.+):agent-turn:\1:([1-9]\d*)$/.exec(id);
    if (!match) return;
    const [, run, ordinal] = match;
    const turns = runs.get(run) ?? [];
    turns.push({ index, ordinal, prefix });
    runs.set(run, turns);
  });
  if (!runs.size) return actions;
  const result = actions.slice();
  for (const turns of runs.values()) {
    // Compare decimal strings without losing precision on 64-bit ordinals.
    turns.sort((a, b) => a.ordinal.length - b.ordinal.length || a.ordinal.localeCompare(b.ordinal));
    turns.forEach(({ index, prefix }, position) => {
      result[index] = { ...actions[index], label: prefix + ' ' + (position + 1) };
    });
  }
  return result;
}

export class Journal {
  private readonly reducer;

  readonly ended = new Set<string>();
  private readonly owners = new Map<string, string>();
  private readonly completed = new Set<string>();
  private readonly base: string;
  private readonly agent: string;
  private stopStream?: () => void;
  private reconnect?: ReturnType<typeof setTimeout>;
  private retries = 0;
  private replyRoot?: string;
  private awaitingTerminal = false;
  private lastProgressAt = 0;
  private stallTimer?: ReturnType<typeof setTimeout>;
  private repairTail?: () => void;
  private waitingForRetry = false;

  // Text completion precedes the root outcome. Give the live stream a
  // short grace period before reading just the missing terminal event.
  private get quietPeriod() {
    return this.awaitingTerminal ? 1200 : 4000;
  }

  get stalledReply() {
    return !!this.replyRoot && Date.now() - this.lastProgressAt >= this.quietPeriod;
  }

  // A heartbeat proves transport liveness only. Check an unfinished reply
  // after a quiet period, then once more if the provider was merely slow.
  // Keep one timer per stream, not one timer per token.
  private armStallCheck() {
    if (!this.repairTail || !this.replyRoot || this.stallTimer !== undefined) return;
    const check = () => {
      this.stallTimer = undefined;
      if (!this.repairTail || !this.replyRoot) return;
      const remaining = this.quietPeriod - Math.max(0, Date.now() - this.lastProgressAt);
      if (remaining > 0) {
        this.stallTimer = setTimeout(check, remaining);
        return;
      }
      this.waitingForRetry = true;
      this.stallTimer = setTimeout(() => {
        this.clearStallCheck();
        this.repairTail?.();
      }, this.awaitingTerminal ? 4000 : 12000);
      this.repairTail();
    };
    this.stallTimer = setTimeout(check, this.quietPeriod);
  }

  private clearStallCheck() {
    this.waitingForRetry = false;
    clearTimeout(this.stallTimer);
    this.stallTimer = undefined;
  }

  private paint?: ReturnType<typeof setTimeout>;
  private paintedAt = -Infinity;
  private before?: number;
  private invalid = false;
  get requiresRebuild() {
    return this.invalid;
  }
  private older: Message[] = [];
  private readonly failures = new Map<string, string>();
  private readonly details = new Map<string, TranscriptPage['details'][number]>();
  private get transcriptPath() {
    return this.base + '/snapshot?' + this.agent + '&limit=40';
  }
  get hasOlder() {
    return this.before !== undefined;
  }
  private hydrate(page: TranscriptPage) {
    const result = this.reducer.apply(page.snapshot);
    if (result.error || result.gap || result.resyncRequired) throw new Error('Invalid transcript');
    this.cursor = page.snapshot.coversThroughSessionSequence;
    this.before = page.nextBeforeSessionSequence ?? undefined;
    for (const detail of page.details) {
      this.details.set(detail.messageId, {
        ...detail,
        actions: detail.actions && replyActions(detail.actions),
      });
    }
  }
  async initialize(owner: string) {
    const page = await recentTranscript(owner, this.session, this.transcriptPath);
    if (page) {
      this.hydrate(page);
      if (page.revision === this.cursor) return;
    }
    await this.catchUp();
  }
  async loadOlder() {
    const before = this.before;
    if (before === undefined) return;
    const revision = this.cursor;
    const page = await olderTranscript(this.session, this.transcriptPath, before, revision);
    if (this.before !== before) return;
    if (this.cursor !== revision) throw new Error('History changed');
    const previous = new Journal(this.session);
    previous.hydrate(page);
    const known = new Set(this.messages().map((row) => row.id));
    this.older = [...previous.messages().filter((row) => !known.has(row.id)), ...this.older];
    this.before = previous.before;
  }
  private cursor = 0;
  get streaming() {
    return !!this.stopStream || this.reconnect !== undefined;
  }
  constructor(readonly session: Session, private readonly terminal?: (kind: string) => void) {
    const { conversation, graph, progress, ui } = NARAD_PROFILE_IDS;
    this.reducer = createNaradReducer({
      sessionId: session.id,
      activeProfiles: [conversation, graph, progress, ui],
    });
    this.base = narad + '/sessions/' + enc(session.id);
    this.agent = 'agentId=' + enc(session.agentId);
  }

  private apply(event: unknown) {
    const before = this.cursor;
    // Live delivery can overtake an in-flight recovery page.
    const sequence = (event as { sessionSequence?: number }).sessionSequence;
    if (sequence !== undefined && sequence <= before) return;
    // A reducer gap marks its state as requiring resync. Reject out-of-order
    // delivery before mutation so reconnect can safely replay from the cursor.
    if (sequence !== undefined && sequence !== before + 1) throw new Error('Missing event');
    // Lifecycle violations (e.g. a redaction for a message outside the
    // hydrated window) can leave the SDK in resync-required state. Never
    // reconnect that reducer or continue displaying a possibly stale page.
    this.invalid = true;
    const result = this.reducer.apply(event);
    if (result.gap || result.resyncRequired || result.error) throw new Error('Session requires recovery');
    this.invalid = false;
    const frame = event as {
      sessionSequence: number;
      type: string;
      runId?: string;
      rootRunId?: string;
      messageId?: string;
    };
    if (!(frame.sessionSequence > before)) return;
    this.cursor = frame.sessionSequence;
    if (native.streamDiagnostics) native.streamTiming(this.cursor, Date.now());
    const { type, runId, rootRunId, messageId } = frame;
    if (runId && (!rootRunId || rootRunId === runId)) {
      if (type === 'run.error') {
        const message = (event as { message?: string }).message;
        this.failures.set(runId, message?.trim() || 'The helper could not complete this request.');
      }
      const completed = type === 'message.text.completed';
      if (completed || type === 'message.text.delta' || type === 'reasoning.delta') {
        if (this.waitingForRetry || completed !== this.awaitingTerminal) this.clearStallCheck();
        this.replyRoot = runId;
        this.awaitingTerminal = completed;
        this.lastProgressAt = Date.now();
        this.armStallCheck();
      } else if (
        runId === this.replyRoot &&
        ['run.finished', 'run.error', 'run.cancelled', 'run.paused', 'interrupt.requested'].includes(type)
      ) {
        this.replyRoot = undefined;
        this.awaitingTerminal = false;
        this.clearStallCheck();
      }
    }
    if (messageId && type === 'message.redacted') {
      this.details.delete(messageId);
      const row = this.older.find((item) => item.id === messageId);
      if (row)
        this.older = this.older.map((item) =>
          item !== row
            ? item
            : {
                id: row.id,
                time: row.time,
                role: row.role,
                text: (event as { displayReplacement?: string }).displayReplacement ?? 'Message hidden',
              },
        );
    }
    if (messageId && (rootRunId || runId)) this.owners.set(messageId, rootRunId || runId!);
    if (messageId && type === 'message.text.completed') this.completed.add(messageId);
    if (runId && ['run.finished', 'run.error', 'run.cancelled'].includes(type)) {
      if (!this.ended.has(runId) && (!rootRunId || rootRunId === runId)) this.terminal?.(type);
      this.ended.add(runId);
    }
  }

  messages(): Message[] {
    const snapshot = this.reducer.getSnapshot();
    // Match the browser's public conversation snapshot by message identity.
    // Never attach orphaned reasoning to an unrelated message or resumed run.
    const reasoning = new Map<string, string>();
    const streaming = new Set<string>();
    for (const part of snapshot.conversation.reasoning) {
      if (!part.messageId || !part.content.trim()) continue;
      reasoning.set(part.messageId, (reasoning.get(part.messageId) ?? '') + part.content);
      if (!part.completed) streaming.add(part.messageId);
    }
    const rows: Message[] = snapshot.conversation.messages.map((message) => ({
      id: message.messageId,
      role: message.role,
      time: message.timestamp,
      root: message.rootRunId ?? this.owners.get(message.messageId) ?? message.runId,
      ...(message.role === 'assistant' && !message.redacted && reasoning.has(message.messageId)
        ? {
            reasoning: reasoning.get(message.messageId),
            reasoningLive:
              streaming.has(message.messageId) &&
              !this.completed.has(message.messageId) &&
              !this.ended.has(message.rootRunId ?? this.owners.get(message.messageId) ?? ''),
          }
        : {}),
      pending:
        !message.redacted &&
        message.streaming &&
        !this.completed.has(message.messageId) &&
        !this.ended.has(message.rootRunId ?? this.owners.get(message.messageId) ?? ''),
      text: message.redacted ? message.displayReplacement ?? 'Message hidden' : message.content,
    }));
    // One row per public action, updated in place by Narad's reducer.
    // Deliberately exclude tool inputs, outputs and private progress.
    const actions = new Map<string, Action[]>();
    function add(root: string, action: Action) {
      const list = actions.get(root) ?? [];
      list.push(action);
      actions.set(root, list);
    }
    for (const steps of snapshot.progressByRun.values())
      for (const step of steps.values()) {
        if (step.privacy === 'public')
          add(step.rootRunId, {
            id: 'progress:' + step.runId + ':' + step.progressId,
            label: step.label,
            time: step.recordedAt,
            status: step.status,
          });
      }
    for (const tool of snapshot.tools.values()) {
      add(tool.rootRunId, {
        id: 'tool:' + tool.toolCallId,
        label: tool.toolName,
        time: tool.startedAt,
        status: tool.open ? 'active' : tool.outcome ?? 'completed',
      });
    }
    for (const interrupt of snapshot.interrupts.values()) {
      if (interrupt.rootRunId)
        add(interrupt.rootRunId, {
          id: 'request:' + interrupt.interruptId,
          label: interrupt.open ? 'Waiting for approval' : 'Approval resolved',
          time: interrupt.requestedAt,
          status: interrupt.open ? 'active' : 'completed',
        });
    }
    const last = new Map<string, Message>();
    for (const row of rows) if (row.root) last.set(row.root, row);
    for (const [root, row] of last) {
      const run = snapshot.runs.get(root);
      const activity = actions.get(root);
      if (activity) row.actions = replyActions(activity.sort((a, b) => (a.time ?? '').localeCompare(b.time ?? '')));
      row.usage = run?.usage;
      if (run?.state === 'error') row.failure = this.failures.get(root);
      row.stage =
        run?.state === 'paused'
          ? 'Waiting for input'
          : run?.state === 'running'
          ? this.awaitingTerminal && root === this.replyRoot
            ? 'Finishing…'
            : 'Working…'
          : run?.state === 'error'
          ? 'Run failed'
          : run?.state === 'cancelled'
          ? 'Stopped'
          : undefined;
    }
    for (const row of rows) {
      const detail = this.details.get(row.id);
      if (detail) {
        row.reasoning = detail.reasoning;
        row.actions = detail.actions;
        row.usage = detail.usage;
        row.stage = detail.stage;
        row.failure = detail.failure ?? (detail.stage === 'Run failed' ? 'The helper could not complete this request.' : undefined);
      }
    }
    return [...this.older, ...rows];
  }

  private replay?: Promise<void>;
  catchUp() {
    this.replay ??= this.readPages().finally(() => {
      this.replay = undefined;
    });
    return this.replay;
  }
  private async readPages() {
    let cursor = this.cursor;
    while (true) {
      const page: { events: unknown[]; nextSessionSequence: number | null } = await request(
        this.base + '/events?' + this.agent + '&limit=500&afterSessionSequence=' + cursor,
      );
      for (const event of page.events) this.apply(event);
      if (page.nextSessionSequence == null) return;
      if (page.nextSessionSequence <= cursor) throw new Error('Invalid history cursor');
      cursor = Math.max(this.cursor, page.nextSessionSequence);
    }
  }

  follow(publish: () => void, recover: () => void, repairTail?: () => void) {
    if (this.streaming) return;
    this.repairTail = repairTail;
    this.armStallCheck();
    const paintNow = () => {
      if (this.paint !== undefined) clearTimeout(this.paint);
      this.paint = undefined;
      this.paintedAt = Date.now();
      publish();
    };
    const path =
      this.base +
      '/stream?' +
      this.agent +
      '&hydrate=false&includeWatch=true&afterSessionSequence=' +
      this.cursor;
    this.stopStream = watch(
      path,
      (event) => {
        const kind = classifyWireRecord(event);
        if (kind === 'watch') {
          recover();
          return;
        }
        if (kind === 'authority' || kind === 'hydrate') {
          const before = this.cursor;
          this.apply(event);
          if (before === this.cursor) return;
          this.retries = 0;
          // Reduce every delta in order, but project at most once per screen frame.
          // Lifecycle and redaction records must take effect immediately.
          const type = (event as { type: string }).type;
          if (type === 'message.text.delta' || type === 'reasoning.delta') {
            // Deliver sparse fragments immediately, even if Choreographer has
            // stopped ticking while an idle chat waits for the provider.
            const remaining = 16 - Math.max(0, Date.now() - this.paintedAt);
            if (remaining <= 0) paintNow();
            else if (this.paint === undefined) this.paint = setTimeout(paintNow, remaining);
          } else paintNow();
        }
      },
      () => {
        this.stopStream = undefined;
        if (this.invalid) {
          this.stop();
          recover();
          return;
        }
        if (this.paint !== undefined) paintNow();
        // The stream endpoint backfills after the last applied sequence. No
        // dependency on a successful directory, file or settings request.
        this.reconnect = setTimeout(() => {
          this.reconnect = undefined;
          this.follow(publish, recover, repairTail);
        }, Math.min(8000, 150 * 2 ** Math.min(this.retries++, 6)));
        if (this.retries > 2) recover();
      },
    );
  }

  stop() {
    this.clearStallCheck();
    this.repairTail = undefined;
    clearTimeout(this.reconnect);
    this.reconnect = undefined;
    if (this.paint !== undefined) clearTimeout(this.paint);
    this.paint = undefined;
    this.stopStream?.();
    this.stopStream = undefined;
  }
}
