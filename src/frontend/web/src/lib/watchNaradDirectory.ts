import { authenticatedFetch } from './authenticatedFetch';

// Workspace revisions invalidate the directory. They never advance the session journal cursor.
export function watchNaradDirectory(refresh: () => void) {
  const lifetime = new AbortController();
  const { signal } = lifetime;
  let revision = 0;
  let delay = 1000;
  let retry: ReturnType<typeof setTimeout> | undefined;
  let batch: ReturnType<typeof setTimeout> | undefined;
  const invalidate = () => {
    if (signal.aborted || batch) return;
    batch = setTimeout(() => {
      batch = undefined;
      refresh();
    }, 350);
  };
  const onVisible = () => {
    if (document.visibilityState === 'visible') invalidate();
  };
  async function subscribe() {
    try {
      const response = await authenticatedFetch('/api/narad/v1/workspace/watch?afterRevision=' + revision, {
        headers: { Accept: 'text/event-stream' },
        cache: 'no-store',
        signal,
      });
      if ([401, 403, 404].includes(response.status)) return;
      if (!response.ok || !response.body) throw new Error('Workspace stream unavailable');
      const reader = response.body.pipeThrough(new TextDecoderStream()).getReader();
      let buffer = '';
      invalidate();
      try {
        while (!signal.aborted) {
          const { done, value } = await reader.read();
          if (done) break;
          buffer += value;
          const lines = buffer.split('\n');
          buffer = lines.pop() ?? '';
          if (buffer.length > 65536) throw new Error('Invalid workspace frame');
          for (const line of lines) {
            if (!line.startsWith('data:')) continue;
            const event = JSON.parse(line.slice(5));
            if (!Number.isSafeInteger(event?.revision) || event.revision < 0) continue;
            delay = 1000;
            revision = event.revision;
            invalidate();
          }
        }
      } finally {
        await reader.cancel();
      }
    } catch {
      // A fresh snapshot on reconnect also covers a Gateway restart.
    }
    if (!signal.aborted) {
      retry = setTimeout(() => void subscribe(), delay);
      delay = Math.min(delay * 2, 30000);
    }
  }
  document.addEventListener('visibilitychange', onVisible);
  void subscribe();
  return () => {
    lifetime.abort();
    clearTimeout(retry);
    clearTimeout(batch);
    document.removeEventListener('visibilitychange', onVisible);
  };
}
