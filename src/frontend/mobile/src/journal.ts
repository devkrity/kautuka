import { DeviceEventEmitter } from 'react-native';
import { createNaradReducer, classifyWireRecord, NARAD_PROFILE_IDS, setNaradClientDebugEnabled } from '@devkrity/narad';
import type { Message, Session } from './client';
import { enc, narad, native, request } from './gateway';

// Never record conversation frames in Android logs.
setNaradClientDebugEnabled(false);

export function watch(path: string, consume: (event: unknown) => void, ended: () => void) {
  let active = true;
  let streamId: string | undefined;
  const subscription = DeviceEventEmitter.addListener(
    'KautukaEvent',
    (frame: { streamId: string; data: string }) => {
      if (!active || !streamId || frame.streamId !== streamId) return;
      try {
        consume(JSON.parse(frame.data));
      } catch {
        stop();
        ended();
      }
    },
  );
  function stop() {
    active = false;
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
  private readonly base: string;
  private readonly agent: string;
  private stopStream?: () => void;
  get streaming() {
    return !!this.stopStream;
  }
  constructor(readonly session: Session) {
    const { conversation, graph, progress, ui } = NARAD_PROFILE_IDS;
    this.reducer = createNaradReducer({
      sessionId: session.id,
      activeProfiles: [conversation, graph, progress, ui],
    });
    this.base = narad + '/sessions/' + enc(session.id);
    this.agent = 'agentId=' + enc(session.agentId);
  }

  private apply(event: unknown) {
    const result = this.reducer.apply(event);
    if (result.gap || result.resyncRequired || result.error) throw new Error('Session requires recovery');
  }

  messages(): Message[] {
    return this.reducer.getSnapshot().conversation.messages.map((message) => ({
      id: message.messageId,
      role: message.role,
      pending: message.streaming,
      text: message.redacted ? message.displayReplacement ?? 'Message hidden' : message.content,
    }));
  }

  async catchUp() {
    let cursor = this.reducer.getSnapshot().lastSessionSequence;
    while (true) {
      const page: { events: unknown[]; nextSessionSequence: number | null } = await request(
        this.base + '/events?' + this.agent + '&limit=100&afterSessionSequence=' + cursor,
      );
      for (const event of page.events) this.apply(event);
      if (page.nextSessionSequence == null) return;
      if (page.nextSessionSequence <= cursor) throw new Error('Invalid history cursor');
      cursor = page.nextSessionSequence;
    }
  }

  follow(publish: () => void, recover: () => void) {
    const path =
      this.base +
      '/stream?' +
      this.agent +
      '&hydrate=false&includeWatch=true&afterSessionSequence=' +
      this.reducer.getSnapshot().lastSessionSequence;
    this.stopStream = watch(
      path,
      (event) => {
        const kind = classifyWireRecord(event);
        if (kind === 'watch') {
          recover();
          return;
        }
        if (kind === 'authority' || kind === 'hydrate') {
          this.apply(event);
          publish();
        }
      },
      () => {
        this.stopStream = undefined;
        recover();
      },
    );
  }

  stop() {
    this.stopStream?.();
    this.stopStream = undefined;
  }
}
