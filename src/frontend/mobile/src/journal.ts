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
  private paint?: number;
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
    const result = this.reducer.apply(event);
    if (result.gap || result.resyncRequired || result.error) throw new Error('Session requires recovery');
    const frame = event as {
      sessionSequence: number;
      type: string;
      runId?: string;
      rootRunId?: string;
      messageId?: string;
    };
    if (!(frame.sessionSequence > before)) return;
    this.cursor = frame.sessionSequence;
    const { type, runId, rootRunId, messageId } = frame;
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
      row.actions = actions.get(root)?.sort((a, b) => (a.time ?? '').localeCompare(b.time ?? ''));
      row.usage = run?.usage;
      row.stage =
        run?.state === 'paused'
          ? 'Waiting for input'
          : run?.state === 'running'
          ? 'Working…'
          : run?.state === 'error'
          ? 'Run failed'
          : run?.state === 'cancelled'
          ? 'Stopped'
          : undefined;
    }
    return rows;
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

  follow(publish: () => void, recover: () => void) {
    if (this.streaming) return;
    const paintNow = () => {
      if (this.paint !== undefined) cancelAnimationFrame(this.paint);
      this.paint = undefined;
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
            if (this.paint === undefined)
              this.paint = requestAnimationFrame(() => {
                this.paint = undefined;
                publish();
              });
          } else paintNow();
        }
      },
      () => {
        this.stopStream = undefined;
        if (this.paint !== undefined) paintNow();
        // The stream endpoint backfills after the last applied sequence. No
        // dependency on a successful directory, file or settings request.
        this.reconnect = setTimeout(() => {
          this.reconnect = undefined;
          this.follow(publish, recover);
        }, Math.min(8000, 150 * 2 ** Math.min(this.retries++, 6)));
        if (this.retries > 2) recover();
      },
    );
  }

  stop() {
    clearTimeout(this.reconnect);
    this.reconnect = undefined;
    if (this.paint !== undefined) cancelAnimationFrame(this.paint);
    this.paint = undefined;
    this.stopStream?.();
    this.stopStream = undefined;
  }
}
