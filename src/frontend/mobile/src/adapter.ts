import { AppState, DeviceEventEmitter } from 'react-native';
import { agentIdentity } from './client';
import type { MobileClient, Queue, Revision, RevisionChange, Snapshot, Session } from './client';
import {
  type Account,
  type Agent,
  sessionClient,
  ApiError,
  directory,
  enc,
  inbox,
  narad,
  native,
  request,
  sessionFrom,
} from './gateway';
import { groupEditors } from './groupEditors';
import { Journal, watch } from './journal';
import { type Editor, editors, InputError } from './editors';

type FileRecord = { id: string; fileName: string };
const file = (item: FileRecord) => ({ id: item.id, name: item.fileName });
const filePath = (id: string) => '/api/sessions/' + enc(id) + '/assets';
const base = (session: Session) => narad + '/agents/' + enc(session.agentId) + '/sessions/' + enc(session.id);
const empty = (status: Snapshot['status']): Snapshot => ({
  status,
  agents: [],
  sessions: [],
  decisions: [],
  settings: [],
  messages: [],
});

export function mobileClient(): MobileClient {
  let state = empty('connecting');
  let account: Account | undefined;
  let journal: Journal | undefined;
  const sent = new Map<string, { session: string; time: string; text: string }>();
  function outgoing(session: string, messages: Snapshot['messages']) {
    for (const message of messages) if (message.root && message.role === 'user') sent.delete(message.root);
    return Array.from(sent, ([root, item]) => ({
      ...item,
      root,
      id: 'sent:' + root,
      role: 'user' as const,
    })).filter((item) => item.session === session);
  }
  let settings: Editor[] = [];
  let knownAgents: Agent[] = [];
  let workspaceCursor = 0;
  let workspaceId = '';
  let extra: Editor[] = [];
  let selection = 0;
  let stopWorkspace: (() => void) | undefined;
  let foreground = true;
  let monitoring = false;
  let connectionAlerts = false;
  let failures = 0;
  let firstFailure = 0;
  let notified = false;
  let backgroundEpoch = 0;
  function recovered() {
    if (notified) alertEvent('online');
    failures = 0;
    firstFailure = 0;
    notified = false;
  }
  // A failed directory or journal refresh alone says nothing about reachability.
  // Confirm over the paired connection on separate background ticks.
  async function checkBackgroundFailure(error: unknown, generation: number, period: number) {
    if (error instanceof ApiError && error.status === 401) {
      unavailable(error);
      return;
    }
    if (!connectionAlerts || !monitoring) return;
    try {
      await request<Account>('/api/auth/me');
      if (period === backgroundEpoch && generation === epoch) recovered();
    } catch (probe) {
      if (period !== backgroundEpoch || generation !== epoch || foreground || !monitoring) return;
      if (probe instanceof ApiError) {
        if (probe.status === 401) unavailable(probe);
        else recovered();
        return;
      }
      if (failures === 0) firstFailure = Date.now();
      failures++;
      if (!notified && failures >= 3 && Date.now() - firstFailure >= 90000) {
        notified = true;
        alertEvent('offline');
      }
    }
  }
  function alertEvent(kind: string) {
    if (!foreground && monitoring) native.notifyEvent(kind);
  }
  let scheduled: ReturnType<typeof setTimeout> | undefined;
  let retry: { kind: string; signature: string; requestId: string } | undefined;
  let epoch = 0;
  let syncing = false;
  let refreshPending = false;
  const listeners = new Set<() => void>();
  const emit = (update: Partial<Snapshot>) => {
    state = { ...state, ...update };
    listeners.forEach((listener) => listener());
  };
  function pause() {
    clearTimeout(poll);
    clearTimeout(echoTimer);
    clearTimeout(queueTimer);
    pollVersion++;
    clearTimeout(scheduled);
    stopWorkspace?.();
    stopWorkspace = undefined;
    journal?.stop();
  }
  function reset(status: Snapshot['status'], notice?: string) {
    pause();
    backgroundEpoch++;
    recovered();
    monitoring = false;
    if (!foreground) native.background?.(false);
    epoch++;
    retry = undefined;
    journal = undefined;
    sent.clear();
    account = undefined;
    settings = [];
    knownAgents = [];
    workspaceCursor = 0;
    workspaceId = '';
    extra = [];
    selection++;
    state = empty(status);
    emit({ notice });
  }
  function schedule(delay = 500) {
    if (!foreground || !account || !listeners.size) return;
    clearTimeout(scheduled);
    scheduled = setTimeout(() => {
      void sync(refreshPending);
    }, delay);
  }

  function unavailable(error: unknown) {
    if (error instanceof ApiError && error.status === 401) {
      const notify = monitoring && !foreground;
      reset('revoked', 'This phone could not sign in. Check whether the owner paused or removed access.');
      if (notify) native.notifyEvent('revoked');
    } else {
      pause();
      emit({ status: 'offline', notice: 'Could not reach Kautuka. Check your connection and try again.' });
      schedule(10000);
    }
  }

  async function loadFiles(id: string) {
    const result = await request<{ assets: FileRecord[] }>(filePath(id));
    return result.assets.map(file);
  }
  let poll: ReturnType<typeof setTimeout> | undefined;
  let pollVersion = 0;
  let echoTimer: ReturnType<typeof setTimeout> | undefined;
  let queueTimer: ReturnType<typeof setTimeout> | undefined;
  async function queue(stream: Journal) {
    const version = ++pollVersion;
    if (!foreground || stream !== journal || !account) return;
    try {
      const data = await request<Queue>(base(stream.session) + '/queue');
      if (!Array.isArray(data.messages)) throw new Error('Queue unavailable');
      if (stream === journal && version === pollVersion) emit({ queue: data, queueError: false });
    } catch (error) {
      if (stream !== journal || version !== pollVersion) return;
      if (error instanceof ApiError && error.status === 401) return unavailable(error);
      emit({ queueError: true });
    }
  }
  // Device and network decisions are outside Narad. Check only the inbox
  // while idle. Chat, directory and queue updates arrive on their watches.
  let checking = false;
  async function checkInbox() {
    if (!account || checking || syncing) return;
    const owner = account,
      generation = epoch,
      period = backgroundEpoch;
    checking = true;
    try {
      const decisions = await inbox(owner);
      if (generation !== epoch || owner !== account || period !== backgroundEpoch || syncing) return;
      recovered();
      if (
        state.inboxAvailable &&
        decisions.some((item) => !state.decisions.some((old) => old.id === item.id && old.kind === item.kind))
      )
        alertEvent('review');
      if (!state.inboxAvailable || JSON.stringify(state.decisions) !== JSON.stringify(decisions))
        emit({ decisions, inboxAvailable: true });
    } catch (error) {
      if (generation !== epoch || period !== backgroundEpoch) return;
      if (!foreground) await checkBackgroundFailure(error, generation, period);
      else if (error instanceof ApiError && error.status === 401) unavailable(error);
      else emit({ inboxAvailable: false });
    } finally {
      checking = false;
    }
  }
  function idleChecks() {
    if (!foreground || !listeners.size || !account) return;
    clearTimeout(poll);
    poll = setTimeout(() => {
      void checkInbox().finally(idleChecks);
    }, 30000);
  }
  function queueChanged(stream: Journal) {
    clearTimeout(queueTimer);
    queueTimer = setTimeout(() => {
      if (stream === journal) void queue(stream);
    }, 120);
  }
  function reconcileRuns(records: Session[], stream?: Journal) {
    if (!stream || !stream.ended.size) return records;
    return records.map((item) =>
      item.id === stream.session.id && item.activeRootRunId && stream.ended.has(item.activeRootRunId)
        ? {
            ...item,
            activeRootRunId: undefined,
            status: item.status === 'In progress' ? undefined : item.status,
          }
        : item,
    );
  }
  function publish(stream: Journal) {
    const sessions = reconcileRuns(state.sessions, stream);
    const messages = stream.messages();
    emit({ sessions, messages, hasOlder: stream.hasOlder, outgoing: outgoing(stream.session.id, messages) });
  }
  function rebuild(stream: Journal) {
    if (stream !== journal) return;
    stream.stop();
    journal = undefined;
    emit({ messages: [], outgoing: [], hasOlder: false });
    void open(stream.session, true).catch(() => {
      // open reports the failure. Do not reattach the invalid reducer.
    });
  }
  function follow(stream: Journal) {
    if ((!foreground && !monitoring) || stream !== journal) return;
    void queue(stream);
    stream.follow(
      () => {
        if (stream === journal) publish(stream);
      },
      () => {
        if (stream !== journal) return;
        if (stream.requiresRebuild) return rebuild(stream);
        queueChanged(stream);
        schedule(250);
      },
      () => {
        void repair(stream);
      },
    );
  }
  async function repair(stream: Journal) {
    if (stream !== journal || (!foreground && !monitoring)) return;
    try {
      await stream.catchUp();
      if (stream === journal) publish(stream);
    } catch (error) {
      if (stream !== journal) return;
      if (error instanceof ApiError && error.status === 401) return unavailable(error);
      if (stream.requiresRebuild) return rebuild(stream);
      // Let the persistent endpoint backfill from the last applied event.
      stream.stop();
      follow(stream);
    }
  }
  async function sync(full: boolean) {
    if (!account) return;
    if (syncing) {
      refreshPending ||= full;
      schedule();
      return;
    }
    refreshPending = false;
    syncing = true;
    const generation = epoch;
    const period = backgroundEpoch;
    try {
      const me = account;
      const sections: string[] = [];
      function missing<T>(section: string, value: T) {
        return (error: unknown) => {
          if (error instanceof ApiError && error.status === 401) throw error;
          sections.push(section);
          return value;
        };
      }
      const [{ agents }, decisions] = await Promise.all([
        full || !knownAgents.length
          ? request<{ agents: Agent[] }>('/api/settings/agents')
          : Promise.resolve({ agents: knownAgents }),
        inbox(me).catch(missing('Inbox', [])),
      ]);
      const [sessions, options] = await Promise.all([
        directory(agents),
        full || !settings.length
          ? editors(me, agents).catch(missing('settings', []))
          : Promise.resolve(settings),
      ]);
      if (generation !== epoch) return;
      const previousRoot = state.sessions.find((item) => item.id === state.activeSessionId)?.activeRootRunId;
      knownAgents = agents;
      settings = options;
      // Retain identity for unchanged approvals, so a response to an old revision cannot win.
      const stable = decisions.map(
        (item) =>
          state.decisions.find(
            (old) =>
              old.id === item.id && old.kind === item.kind && JSON.stringify(old) === JSON.stringify(item),
          ) ?? item,
      );
      recovered();
      if (
        state.inboxAvailable &&
        stable.some((item) => !state.decisions.some((old) => old.id === item.id && old.kind === item.kind))
      )
        alertEvent('review');
      emit({
        agents: agents
          .filter((a) => a.enabled !== false)
          .map(({ id, name, persona }) => ({ id, name, ...agentIdentity(persona) })),
        sessions: reconcileRuns(sessions, journal),
        decisions: stable,
        inboxAvailable: !sections.includes('Inbox'),
        settings: options.map((entry) => entry.item),
        admin: me.role.toLowerCase() === 'admin',
        user: me.displayName || me.username,
      });
      const active = journal;
      if (active && !sessions.some((session) => session.id === active.session.id)) {
        active.stop();
        journal = undefined;
        emit({ messages: [], activeSessionId: undefined, attachments: [], queuedFiles: [] });
      } else if (active) {
        if (!active.streaming) {
          follow(active);
          publish(active);
        } else if (full) queueChanged(active);
        const currentRoot = sessions.find((item) => item.id === active.session.id)?.activeRootRunId;
        // Check only the missing tail on resume, explicit refresh or a
        // directory transition that arrived before its terminal event.
        // The directory can miss the entire run if its updates coalesce.
        if (
          full ||
          (!currentRoot && active.stalledReply) ||
          (previousRoot && previousRoot !== currentRoot && !active.ended.has(previousRoot))
        )
          void repair(active);
        if (full) {
          const attachments = await loadFiles(active.session.id).catch(missing('files', []));
          if (generation === epoch && active === journal) emit({ attachments });
        }
      }
      if (generation !== epoch) return;
      emit({
        status: 'online',
        notice: sections.length
          ? 'Refresh to reload ' + sections.join(', ') + '.'
          : full || state.notice?.startsWith('Refresh to reload') || state.status === 'offline'
          ? undefined
          : state.notice,
        pairingCode: undefined,
      });
      if (foreground && !stopWorkspace) {
        stopWorkspace = watch(
          narad + '/workspace/watch' + (workspaceCursor ? '?afterRevision=' + workspaceCursor : ''),
          (event) => {
            if (!classifyChange(event)) return;
            const update = event as {
              type?: string;
              sessionId?: string;
              revision?: number;
              workspaceId?: string;
            };
            if (update.workspaceId && typeof update.revision === 'number') {
              if (
                update.workspaceId === workspaceId &&
                update.revision <= workspaceCursor &&
                update.type !== 'workspace.revision'
              )
                return;
              workspaceId = update.workspaceId;
              workspaceCursor = update.revision;
            }
            if (journal && (!update.sessionId || update.sessionId === journal.session.id))
              queueChanged(journal);
            schedule(300);
          },
          () => {
            stopWorkspace = undefined;
            schedule(3000);
          },
        );
      }
      if (refreshPending) schedule();
      idleChecks();
    } catch (error) {
      if (generation === epoch && period === backgroundEpoch) {
        if (foreground) unavailable(error);
        else await checkBackgroundFailure(error, generation, period);
      }
    } finally {
      syncing = false;
    }
  }
  function classifyChange(event: unknown) {
    return !!event && typeof event === 'object' && 'eventId' in event;
  }
  async function identify(confirming: boolean) {
    const generation = epoch;
    try {
      const me = await request<Account>('/api/auth/me');
      if (generation !== epoch) return;
      if (account && account.id !== me.id) reset('connecting');
      account = me;
      await sync(true);
    } catch (error) {
      if (generation !== epoch) return;
      if (confirming)
        emit({
          status: 'confirm',
          notice:
            'Approve the matching code from your Kautuka account first. If the invitation expired, cancel and request a new one.',
        });
      else unavailable(error);
    }
  }
  function online() {
    if (state.status !== 'online' || !account) throw new Error('Unavailable');
  }
  function current() {
    online();
    const session = state.sessions.find((item) => item.id === state.activeSessionId);
    if (!session || session.id !== journal?.session.id) throw new Error('No session');
    return session;
  }
  async function open(session: Session, replay = false): Promise<void> {
    online();
    const generation = ++epoch;
    journal?.stop();
    const next = new Journal(session, (kind) => {
      if (journal !== next) return;
      alertEvent(kind);
      void loadFiles(session.id)
        .then((attachments) => {
          if (next === journal) emit({ attachments });
        })
        .catch(() => {});
    });
    try {
      if (replay) await next.catchUp();
      else await next.initialize(account!.id);
      if (generation !== epoch) return;
      journal = next;
      const messages = next.messages();
      const sessions = [session, ...state.sessions.filter((item) => item.id !== session.id)];
      emit({
        sessions: reconcileRuns(sessions, next),
        activeSessionId: session.id,
        hasOlder: next.hasOlder,
        messages,
        outgoing: outgoing(session.id, messages),
        queue: undefined,
        queueError: false,
        attachments: [],
        queuedFiles: [],
        notice: undefined,
      });
      follow(next);
      void loadFiles(session.id)
        .then((attachments) => {
          if (next === journal) emit({ attachments });
        })
        .catch(() => {
          if (next === journal) emit({ notice: 'Refresh to reload files.' });
        });
    } catch (error) {
      if (!replay && generation === epoch && next.requiresRebuild) return open(session, true);
      if (generation === epoch && error instanceof ApiError && error.status === 401) {
        unavailable(error);
      } else if (generation === epoch) {
        if (journal) follow(journal);
        emit({ notice: 'Could not load this chat. Refresh to check whether it is available.' });
        schedule();
      }
      throw new Error('Unable to open');
    }
  }
  async function requestId(kind: string, signature: string) {
    if (retry && retry.kind === kind && retry.signature === signature) return retry.requestId;
    retry = { kind, signature, requestId: await native.requestId() };
    return retry.requestId;
  }
  async function write<T>(work: () => Promise<T>) {
    const generation = epoch;
    try {
      const response = await work();
      if (generation !== epoch) throw new Error('Account changed');
      return response;
    } catch (error) {
      if (generation === epoch) {
        if (error instanceof ApiError && error.status === 401) unavailable(error);
        else {
          emit({
            notice:
              error instanceof InputError
                ? error.message
                : error instanceof ApiError && error.status === 409
                ? 'This change needs another review. Refresh, or check the setting on your computer.'
                : 'Could not confirm the change. Refresh before trying again.',
          });
        }
      }
      throw error;
    }
  }

  return {
    getSnapshot: () => state,
    subscribe(listener) {
      listeners.add(listener);
      const events = AppState.addEventListener('change', (status) => {
        const active = status === 'active';
        if (foreground === active) return;
        const period = ++backgroundEpoch;
        recovered();
        foreground = active;
        if (!foreground) {
          clearTimeout(poll);
          clearTimeout(scheduled);
          stopWorkspace?.();
          stopWorkspace = undefined;
          void native
            .privacySettings?.()
            .then((prefs) => {
              if (period !== backgroundEpoch || foreground || !account || !listeners.size) return;
              connectionAlerts = !!prefs.connectionAlerts;
              monitoring = prefs.alerts;
              if (!monitoring) pause();
              else native.background(true);
            })
            .catch(() => {
              if (!foreground) pause();
            });
        } else {
          monitoring = false;
          native.background?.(false);
          // Resume the selected chat before loading the rest of the workspace.
          // A stopped stream backfills on attachment. A surviving stream may
          // have missed delivery while Android suspended JS.
          if (state.status === 'online' && journal) {
            if (!journal.streaming) follow(journal);
            else void repair(journal);
          }
          if (state.status === 'online') schedule(0);
        }
      });
      const background = DeviceEventEmitter.addListener('KautukaBackground', () => {
        if (!foreground && monitoring && account && !syncing) void checkInbox();
      });
      return () => {
        background.remove();
        events.remove();
        listeners.delete(listener);
        if (!listeners.size) {
          backgroundEpoch++;
          monitoring = false;
          pause();
          native.background?.(false);
        }
      };
    },
    async refresh() {
      if (state.status === 'confirm' || state.status === 'pairing') return;
      try {
        if (!account) {
          if (state.status === 'offline') emit({ status: 'connecting', notice: undefined });
          const code = await native.pendingCode();
          if (code && (await native.restore())) {
            emit({ status: 'confirm', pairingCode: code });
            return;
          }
          if (!(await native.restore())) {
            reset('unpaired');
            return;
          }
        }
        await identify(false);
      } catch (error) {
        unavailable(error);
      }
    },
    async pair(invitation) {
      if (state.status !== 'unpaired') return;
      if (await native.restore()) {
        await identify(false);
        return;
      }
      reset('pairing');
      try {
        const code = await native.pair(invitation);
        if (!/^\d{6}$/.test(code)) throw new Error('Invalid code');
        emit({ status: 'confirm', pairingCode: code });
      } catch {
        reset(
          'unpaired',
          'Could not connect. Ask for a fresh invitation and check that the computer is online.',
        );
      }
    },
    async confirm() {
      if (state.status === 'confirm') await identify(true);
    },
    async disconnect() {
      await native.disconnect();
      reset('unpaired');
    },
    open,
    async loadOlder() {
      const stream = journal;
      if (!stream?.hasOlder) return;
      try {
        await stream.loadOlder();
        if (stream === journal) publish(stream);
      } catch (error) {
        if (stream !== journal) return;
        if (error instanceof ApiError && error.status === 401) return unavailable(error);
        if (error instanceof ApiError && error.status === 409) await repair(stream);
        throw new Error('Could not load older messages. Try again.');
      }
    },
    async create(agentId) {
      online();
      const id = await requestId('create', agentId);
      const entry = await write(() => sessionClient.createSession({ agentId, requestId: id }));
      await open(sessionFrom(entry, state.agents));
      retry = undefined;
    },
    async send(message) {
      const owner = account;
      const session = current();
      const assetIds = (state.queuedFiles ?? []).map((item) => item.id);
      const id = await requestId('send', JSON.stringify([session.id, message, assetIds]));
      const time = new Date().toISOString();
      const turn = await native.turnId(account!.id, session.agentId, session.id, id);
      if (current().id !== session.id) throw new Error('Session changed');
      await write(async () => {
        const result = await request<{ status: string; detail?: string }>(base(session) + '/messages', {
          message,
          assetIds,
          requestId: id,
        });
        if (!['accepted', 'already_applied'].includes(result.status)) throw new Error('Message rejected');
        if (!result.detail && state.activeSessionId === session.id)
          sent.set(turn, { session: session.id, time, text: message });
      });
      retry = undefined;
      if (owner === account && state.activeSessionId === session.id)
        native.rememberAsk(null, session.agentId, session.id);
      emit({ queuedFiles: [], notice: undefined, outgoing: outgoing(session.id, state.messages) });
      if (journal) void queue(journal);
      const stream = journal;
      if (stream && sent.has(turn)) {
        clearTimeout(echoTimer);
        echoTimer = setTimeout(() => {
          if (sent.has(turn) && journal === stream && (foreground || monitoring)) {
            // A POST reached Gateway but the live user event never did.
            // Reattach from our cursor, without retrying the command.
            stream.stop();
            follow(stream);
          }
        }, 3000);
      }
    },
    async removeQueued(target) {
      const session = current();
      const ids =
        state.queue?.messages.filter((item) =>
          'messageId' in target
            ? target.messageId === item.id
            : (item.order ?? Infinity) <= target.throughOrder,
        ) ?? [];
      const result = await write(() => request<{ removed: number }>(base(session) + '/queue/remove', target));
      if (result.removed > 0) {
        for (const item of ids) sent.delete(item.id);
        emit({ outgoing: outgoing(session.id, state.messages) });
      }
      if (journal) void queue(journal);
    },
    async stopRun() {
      const session = current();
      if (!session.activeRootRunId) return;
      await write(() =>
        request(base(session) + '/commands/stop-active-root', { runId: session.activeRootRunId }),
      );
      await sync(false);
    },
    async decide(item, action, reason) {
      online();
      if (!state.decisions.includes(item) || !item.actions.some((a) => a.id === action))
        throw new Error('Stale decision');
      await write(async () => {
        if (item.kind === 'device') {
          const path = '/api/remote/devices/' + enc(item.id);
          if (action === 'approve') await request(path + '/approve', { code: item.code });
          else await request(path, undefined, 'DELETE');
        } else if (item.network) {
          await request('/api/network-access/requests/' + enc(item.id) + '/decision', {
            allow: action === 'allow',
            scope: item.network.scope,
            expectedRevision: item.network.revision,
          });
        } else {
          const result = await request<{ status: string }>(narad + '/commands/resolve-interrupt', {
            interruptId: item.id,
            decision: action,
            reason,
          });
          if (!['accepted', 'already_applied', 'expired'].includes(result.status))
            throw new Error('Decision rejected');
        }
      });
      await sync(false);
    },
    async revisions(item) {
      online();
      if (!item.agent || !settings.some((entry) => entry.item === item)) throw new Error('Settings changed');
      const result = await request<{ revisions: Revision[] }>(
        '/api/settings/agents/' + enc(item.agent.id) + '/revisions',
      );
      return result.revisions.sort((a, b) => b.revision - a.revision);
    },
    async changes(item, revision) {
      online();
      if (
        !item.agent ||
        !settings.some((entry) => entry.item === item) ||
        !Number.isSafeInteger(revision) ||
        revision < 1
      )
        throw new Error('Settings changed');
      return (
        await request<{ changes: RevisionChange[] }>(
          '/api/settings/agents/' + enc(item.agent.id) + '/revisions/' + revision + '/diff',
        )
      ).changes;
    },
    closeGroup() {
      selection++;
      extra = [];
    },
    async openGroup(name, selected) {
      online();
      extra = [];
      const ticket = ++selection;
      const me = account!;
      const agents = ['Channels', 'Workflows', 'Memory'].includes(name)
        ? (await request<{ agents: Agent[] }>('/api/settings/agents')).agents
        : [];
      if (ticket !== selection || account !== me) return [];
      const rows = await groupEditors(name, me, agents, selected);
      if (ticket !== selection || account !== me) return [];
      extra = rows;
      return rows.map((row) => row.item);
    },
    async configure(item, option, values) {
      online();
      const editor = [...settings, ...extra].find((entry) => entry.item === item);
      if (!editor || !item.options.some((o) => o.id === option)) throw new Error('Settings changed');
      await write(() => editor.save(option, values ?? {}));
      await sync(true);
    },
    async attach() {
      const session = current();
      const response = await native.upload(filePath(session.id));
      if (!response || session.id !== state.activeSessionId) return;
      const attachment = file(JSON.parse(response));
      emit({ queuedFiles: [...(state.queuedFiles ?? []), attachment] });
    },
    removeFile(id) {
      emit({ queuedFiles: state.queuedFiles?.filter((item) => item.id !== id) });
    },
    async download(id) {
      const session = current();
      const attachment = state.attachments?.find((item) => item.id === id);
      if (!attachment) return;
      await native.download(filePath(session.id) + '/' + enc(id), attachment.name);
    },
  };
}

export const client = mobileClient();
