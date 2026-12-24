import { lazy, Suspense } from 'react';

const Devices = lazy(async () => ({ default: (await import('./RemoteAccess')).RemoteAccess }));

export function RemoteAccess({ admin }: { admin?: boolean }) {
  return (
    <Suspense fallback={<p role="status">Loading devices…</p>}>
      <Devices admin={admin} />
    </Suspense>
  );
}
