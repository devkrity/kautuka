import { AppState, DeviceEventEmitter } from 'react-native';
import type { MobileClient, Queue, Snapshot, Session } from './client';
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
  let state = empty('unpaired');
  let account: Account | undefined;
  let journal: Journal | undefined;
  let settings: Editor[] = [];
  let stopWorkspace: (() => void) | undefined;
  let foreground = true;
  let monitoring = false;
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
    pollVersion++;
    clearTimeout(scheduled);
    stopWorkspace?.();
    stopWorkspace = undefined;
    journal?.stop();
  }
  function reset(status: Snapshot['status'], notice?: string) {
    pause();
    monitoring = false;
    if (!foreground) native.background?.(false);
    epoch++;
    retry = undefined;
    journal = undefined;
    account = undefined;
    settings = [];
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
      if (state.status !== 'offline') alertEvent('offline');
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
  async function queue(stream: Journal) {
    clearTimeout(poll);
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
    if (stream === journal && version === pollVersion && foreground && listeners.size)
      poll = setTimeout(
        () => {
          void queue(stream);
        },
        state.queue?.messages.length ||
          state.sessions.find((x) => x.id === stream.session.id)?.activeRootRunId
          ? 1500
          : 5000,
      );
  }
  function publish(stream: Journal) {
    const sessions = state.sessions.map((item) =>
      item.id === stream.session.id && item.activeRootRunId && stream.ended.has(item.activeRootRunId)
        ? {
            ...item,
            activeRootRunId: undefined,
            status: item.status === 'In progress' ? undefined : item.status,
          }
        : item,
    );
    emit({ sessions, messages: stream.messages(), entries: stream.entries });
  }
  function follow(stream: Journal) {
    if ((!foreground && !monitoring) || stream !== journal) return;
    void queue(stream);
    stream.follow(
      () => {
        if (stream === journal) publish(stream);
      },
      () => schedule(1000),
    );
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
        request<{ agents: Agent[] }>('/api/settings/agents'),
        inbox(me).catch(missing('Inbox', [])),
      ]);
      const [sessions, options] = await Promise.all([
        directory(agents),
        full || !settings.length
          ? editors(me, agents).catch(missing('settings', []))
          : Promise.resolve(settings),
      ]);
      if (generation !== epoch) return;
      settings = options;
      // Retain identity for unchanged approvals, so a response to an old revision cannot win.
      const stable = decisions.map(
        (item) =>
          state.decisions.find(
            (old) =>
              old.id === item.id && old.kind === item.kind && JSON.stringify(old) === JSON.stringify(item),
          ) ?? item,
      );
      if (state.status === 'offline') alertEvent('online');
      if (
        state.inboxAvailable &&
        stable.some((item) => !state.decisions.some((old) => old.id === item.id && old.kind === item.kind))
      )
        alertEvent('review');
      emit({
        agents: agents.filter((a) => a.enabled !== false).map(({ id, name }) => ({ id, name })),
        sessions,
        decisions: stable,
        inboxAvailable: !sections.includes('Inbox'),
        settings: options.map((entry) => entry.item),
        user: me.displayName || me.username,
      });
      const active = journal;
      if (active && !sessions.some((session) => session.id === active.session.id)) {
        active.stop();
        journal = undefined;
        emit({ messages: [], activeSessionId: undefined, attachments: [], queuedFiles: [] });
      } else if (active) {
        const root = sessions.find((item) => item.id === active.session.id)?.activeRootRunId;
        if (full || (!root && state.messages.some((message) => message.pending))) active.stop();
        const [, attachments] = await Promise.all([
          active.streaming ? Promise.resolve() : active.catchUp(),
          loadFiles(active.session.id).catch(missing('files', [])),
        ]);
        if (generation !== epoch) return;
        if (active === journal) {
          emit({ attachments });
          publish(active);
          if (!active.streaming) follow(active);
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
          narad + '/workspace/watch',
          (event) => {
            if (classifyChange(event)) schedule();
          },
          () => {
            stopWorkspace = undefined;
            schedule(3000);
          },
        );
      }
      schedule(refreshPending ? 500 : 15000);
    } catch (error) {
      if (generation === epoch) unavailable(error);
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
  async function open(session: Session) {
    online();
    const generation = ++epoch;
    journal?.stop();
    const next = new Journal(session, (kind) => {
      if (journal === next) alertEvent(kind);
    });
    try {
      const [, attachments] = await Promise.all([next.catchUp(), loadFiles(session.id)]);
      if (generation !== epoch) return;
      journal = next;
      const sessions = [session, ...state.sessions.filter((item) => item.id !== session.id)];
      emit({
        sessions,
        activeSessionId: session.id,
        messages: next.messages(),
        entries: next.entries,
        queue: undefined,
        queueError: false,
        attachments,
        queuedFiles: [],
        notice: undefined,
      });
      follow(next);
      schedule();
    } catch {
      if (generation === epoch) {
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
        foreground = status === 'active';
        if (!foreground) {
          clearTimeout(poll);
          clearTimeout(scheduled);
          stopWorkspace?.();
          stopWorkspace = undefined;
          void native
            .privacySettings?.()
            .then((prefs) => {
              if (foreground || !account || !listeners.size) return;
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
          schedule(1500);
        }
      });
      const background = DeviceEventEmitter.addListener('KautukaBackground', () => {
        if (!foreground && monitoring && account && !syncing) void sync(false);
      });
      return () => {
        background.remove();
        events.remove();
        listeners.delete(listener);
        if (!listeners.size) {
          pause();
          native.background?.(false);
        }
      };
    },
    async refresh() {
      if (state.status === 'confirm' || state.status === 'pairing') return;
      try {
        if (!account) {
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
    async create(agentId) {
      online();
      const id = await requestId('create', agentId);
      const entry = await write(() => sessionClient.createSession({ agentId, requestId: id }));
      await open(sessionFrom(entry, state.agents));
      retry = undefined;
    },
    async send(message) {
      const session = current();
      const assetIds = (state.queuedFiles ?? []).map((item) => item.id);
      const id = await requestId('send', JSON.stringify([session.id, message, assetIds]));
      await write(async () => {
        const result = await request<{ status: string }>(base(session) + '/messages', {
          message,
          assetIds,
          requestId: id,
        });
        if (!['accepted', 'already_applied'].includes(result.status)) throw new Error('Message rejected');
      });
      retry = undefined;
      emit({ queuedFiles: [], notice: undefined });
      if (journal) void queue(journal);
      schedule();
    },
    async removeQueued(target) {
      const session = current();
      await write(() => request(base(session) + '/queue/remove', target));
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
    async configure(item, option, values) {
      online();
      const editor = settings.find((entry) => entry.item === item);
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
