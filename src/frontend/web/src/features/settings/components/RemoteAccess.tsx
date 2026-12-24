import { useCallback, useEffect, useRef, useState } from 'react';
import { QRCodeSVG } from 'qrcode.react';
import { Check, Copy, RefreshCw, Smartphone } from 'lucide-react';
import { apiClient } from '@/lib/apiClient';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { settingsAdmin } from '../api/settingsAdmin';
import { RemoteSetup } from './RemoteSetup';

interface Device {
  id: string;
  userId: string;
  label: string;
  status: 'invited' | 'pending' | 'active' | 'revoked';
  code?: string | null;
  expiresAt: string | null;
}

interface Inventory {
  setupAvailable?: boolean;
  setupState?: 'available' | 'starting' | 'ready' | 'unavailable' | 'legacy' | 'interrupted';
  guidedOnly?: boolean;
  managedCleanup?: boolean;
  cleanupPending?: number;
  managedEnrollment?: boolean;
  enabled: boolean;
  paused: boolean;
  devices: Device[];
}
interface Invitation {
  key?: string;
  peer?: string;
  id: string;
  secret: string;
  certificate: string;
  expiresAt: string;
}
interface Pairing {
  id: string;
  link: string;
  expiresAt: string;
  remote: boolean;
}
type User = { id: string; username: string };

function isTailnetAddress(address: string) {
  const parts = address.split('.');
  return (
    parts.length === 4 &&
    parts[0] === '100' &&
    Number(parts[1]) >= 64 &&
    Number(parts[1]) < 128 &&
    parts.every((part) => /^(0|[1-9]\d{0,2})$/.test(part) && Number(part) <= 255)
  );
}

// Only the local browser and the phone receive the Tailscale credential.
function pairingLink({ id, secret, certificate }: Invitation, peer: string, key: string | null) {
  const network = key === null ? { enrollment: 'owner-browser' } : { key };
  const bytes = new TextEncoder().encode(
    JSON.stringify({ id, secret, certificate, peer, ...network })
  );
  const payload = btoa(String.fromCharCode(...bytes))
    .replace(/\+/g, '-')
    .replace(/\//g, '_')
    .replace(/=+$/, '');
  return 'kautuka://pair#' + payload;
}

function InvitationDisplay({ pairing, hide }: { pairing: Pairing; hide: () => void }) {
  const [message, setMessage] = useState('');
  const showQr = !pairing.remote && pairing.link.length <= 2900;
  async function copy() {
    try {
      await navigator.clipboard.writeText(pairing.link);
      setMessage('Copied. Clear your clipboard after sending.');
    } catch {
      setMessage('Clipboard unavailable. Use a secure browser on the Kautuka computer.');
    }
  }

  return (
    <section className="space-y-3 rounded-xl border bg-card p-4">
      <h3 className="font-semibold">
        {showQr ? 'Scan with Kautuka on Android' : 'Send the invitation privately'}
      </h3>
      {showQr && (
        <QRCodeSVG
          value={pairing.link}
          level="L"
          marginSize={4}
          size={448}
          title="Private phone invitation"
          className="mx-auto h-auto w-full max-w-md"
        />
      )}
      <p>
        Expires {new Date(pairing.expiresAt).toLocaleString()}. Keep this invitation private. It
        contains a Tailscale key.
      </p>
      <p>
        {showQr
          ? 'Scan the code to request access.'
          : 'Ask the recipient to select Paste invitation in the app.'}{' '}
        The recipient must sign in to their own account and compare the numbers under Your Profile →
        Devices.
      </p>
      <div className="flex flex-wrap gap-2">
        <Button type="button" variant="outline" onClick={() => void copy()}>
          <Copy className="size-4" />
          Copy invitation
        </Button>
        <Button type="button" variant="ghost" onClick={hide}>
          Hide invitation
        </Button>
      </div>
      {message && <p role="status">{message}</p>}
    </section>
  );
}

export function RemoteAccess({ admin = false }: { admin?: boolean }) {
  const [state, setState] = useState<Inventory>();
  const [users, setUsers] = useState<User[]>([]);
  const [userId, setUserId] = useState('');
  const [remote, setRemote] = useState(false);
  const [peer, setPeer] = useState('');
  const [key, setKey] = useState('');
  const [browserLogin, setBrowserLogin] = useState(false);
  const [pairing, setPairing] = useState<Pairing>();
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState(false);
  const [error, setError] = useState('');
  const [removing, setRemoving] = useState('');
  const request = useRef(0);
  const running = useRef(false);

  const refresh = useCallback(async () => {
    const seq = ++request.current;
    try {
      const { data } = await apiClient.get<Inventory>('/remote/devices');
      if (seq !== request.current) return;
      setState(data);
      setFailed(false);
      if (data.paused || !data.enabled) setKey('');
      setPairing((old) =>
        old &&
        data.enabled &&
        !data.paused &&
        data.devices.some((device) => device.id === old.id && device.status === 'invited')
          ? old
          : undefined
      );
    } catch {
      if (seq !== request.current) return;
      setFailed(true);
      setPairing(undefined);
    }
  }, []);

  useEffect(() => {
    void refresh();
    return () => {
      request.current++;
    };
  }, [refresh]);

  useEffect(() => {
    if (!admin || !state?.enabled) return;
    let active = true;
    void settingsAdmin
      .listUsers()
      .then(({ data }) => {
        if (active)
          setUsers(
            data.users
              .filter((user) => user.isActive && user.role === 'user')
              .map(({ id, username }) => ({ id, username }))
          );
      })
      .catch(() => {
        if (active)
          setError('Could not load the list of people. Reopen Remote access to try again.');
      });
    return () => {
      active = false;
    };
  }, [admin, state?.enabled]);

  const waiting = state?.devices.some(
    (device) => device.status === 'pending' || device.status === 'invited'
  );
  useEffect(() => {
    if (!waiting || busy || failed) return;
    const timer = setInterval(() => {
      void refresh();
    }, 3000);
    return () => clearInterval(timer);
  }, [waiting, busy, failed, refresh]);

  useEffect(() => {
    if (!pairing) return;
    const timer = setTimeout(
      () => setPairing(undefined),
      Math.max(0, Date.parse(pairing.expiresAt) - Date.now())
    );
    return () => clearTimeout(timer);
  }, [pairing]);

  async function change(work: () => Promise<unknown>, failure?: string) {
    if (running.current) return;
    running.current = true;
    request.current++;
    setBusy(true);
    setError('');
    try {
      await work();
      setRemoving('');
    } catch {
      setError(
        failure ??
          'Could not complete that change. Check the current device list before trying again.'
      );
    } finally {
      await refresh();
      running.current = false;
      setBusy(false);
    }
  }

  const managed = admin && state?.managedEnrollment;
  const ownerLogin = !managed && admin && !userId && browserLogin;
  const validPeer = isTailnetAddress(peer.trim());
  const validKey = /^tskey-auth-\S+$/.test(key.trim());
  function invite() {
    if (!managed && (!validPeer || (!ownerLogin && !validKey))) return;
    void change(
      async () => {
        setKey('');
        const { data } = await apiClient.post<Invitation>('/remote/invitations', {
          ...(userId ? { userId } : {}),
          remote,
          ...(managed ? { managed: true } : {}),
        });
        if (managed && (!data.key || !data.peer)) throw new Error('Missing network credentials');
        setPairing({
          id: data.id,
          expiresAt: data.expiresAt,
          remote,
          link: pairingLink(
            data,
            managed ? data.peer! : peer.trim(),
            managed ? data.key! : ownerLogin ? null : key.trim()
          ),
        });
      },
      managed
        ? 'Could not create a phone key. Check Network access for api.tailscale.com and verify the owner setup.'
        : undefined
    );
  }

  if (failed)
    return (
      <div className="space-y-2">
        <p role="alert">The phone list is unavailable.</p>
        <Button type="button" onClick={() => void refresh()}>
          Try again
        </Button>
      </div>
    );
  if (!state) return <p role="status">Checking remote access…</p>;
  if (!state.enabled)
    return (
      <p className="text-sm text-muted-foreground">
        Remote access is off.{' '}
        {admin
          ? 'The appliance needs RemoteHost and a private Tailscale network before you can connect a phone.'
          : 'Ask your administrator to set up remote access before connecting a phone.'}
      </p>
    );

  return (
    <div className="space-y-4 text-sm">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <h3 className="flex items-center gap-2 font-semibold">
          <Smartphone className="size-4" />
          {state.paused ? 'Remote access paused' : 'Android devices'}
        </h3>
        <div className="flex flex-wrap gap-2">
          <Button
            type="button"
            variant="outline"
            size="sm"
            disabled={busy}
            onClick={() => void refresh()}
          >
            <RefreshCw className="size-4" />
            Refresh
          </Button>
          {admin && (
            <Button
              type="button"
              variant="outline"
              size="sm"
              disabled={busy}
              onClick={() =>
                void change(() => apiClient.put('/remote/pause', { paused: !state.paused }))
              }
            >
              {state.paused ? 'Resume remote access' : 'Pause for everyone'}
            </Button>
          )}
        </div>
      </div>
      {error && (
        <p role="alert" className="text-destructive">
          {error}
        </p>
      )}
      {admin && !state.paused && !pairing && (
        <RemoteSetup
          refresh={refresh}
          available={
            state.setupAvailable === true ||
            ['legacy', 'ready', 'interrupted', 'unavailable'].includes(state.setupState ?? '')
          }
          mode={state.setupState}
        />
      )}
      {admin && state.setupState === 'starting' && (
        <p role="status">Connecting this server to Tailscale. Refresh to check progress.</p>
      )}
      {admin && state.setupState === 'unavailable' && (
        <p role="alert">Cannot check Tailscale setup. Check network access and refresh.</p>
      )}
      {admin && !!state.cleanupPending && (
        <p role="status">
          Pending Tailscale removals ({state.cleanupPending}). Kautuka will retry automatically.
        </p>
      )}
      {state.paused ? (
        <p>Paired phones cannot use Kautuka until an administrator resumes access.</p>
      ) : pairing ? (
        <InvitationDisplay pairing={pairing} hide={() => setPairing(undefined)} />
      ) : null}
      {state.devices.map((device) => {
        const path = '/remote/devices/' + encodeURIComponent(device.id);
        const owner =
          users.find((person) => person.id === device.userId)?.username ?? device.userId;
        return (
          <section key={device.id} className="space-y-3 rounded-xl border bg-card p-4">
            <div className="flex flex-wrap items-start justify-between gap-2">
              <div className="min-w-0 break-words">
                <h4 className="font-medium">
                  {device.label || 'Phone invitation'}
                  {admin && ' · ' + owner}
                </h4>
                <p className="text-muted-foreground">
                  {device.status === 'invited'
                    ? 'Waiting for the phone'
                    : device.status === 'pending'
                      ? 'Waiting for account holder confirmation'
                      : device.status === 'revoked'
                        ? 'Access removed'
                        : 'Paired'}
                  {device.expiresAt && ' · Expires ' + new Date(device.expiresAt).toLocaleString()}
                </p>
              </div>
              {removing !== device.id && (
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  disabled={busy}
                  onClick={() => setRemoving(device.id)}
                >
                  {device.status === 'active' || device.status === 'revoked'
                    ? 'Remove device'
                    : 'Cancel invitation'}
                </Button>
              )}
            </div>
            {removing === device.id ? (
              <>
                <p>
                  {state.managedCleanup
                    ? 'This removes Kautuka access immediately. Kautuka will also remove verified phones enrolled through automatic setup. Remove older phones in Tailscale separately.'
                    : 'This removes Kautuka access. Remove the phone or revoke the unused key in Tailscale separately.'}
                </p>
                <div className="flex flex-wrap gap-2">
                  <Button
                    type="button"
                    disabled={busy}
                    variant="destructive"
                    onClick={() => void change(() => apiClient.delete(path))}
                  >
                    Confirm removal
                  </Button>
                  <Button type="button" variant="ghost" onClick={() => setRemoving('')}>
                    Keep
                  </Button>
                </div>
              </>
            ) : (
              device.status === 'pending' &&
              device.code &&
              !state.paused && (
                <>
                  <p>Compare this code on the phone. If it differs, cancel the invitation.</p>
                  <p className="font-mono text-2xl tracking-widest">{device.code}</p>
                  <Button
                    type="button"
                    disabled={busy}
                    onClick={() =>
                      void change(() => apiClient.post(path + '/approve', { code: device.code }))
                    }
                  >
                    <Check className="size-4" />
                    Codes match, approve phone
                  </Button>
                </>
              )
            )}
          </section>
        );
      })}
      {!state.paused && !pairing && state.managedEnrollment && !admin && (
        <p>Ask the owner for a QR code or private invitation. Return here to confirm your phone.</p>
      )}
      {!state.paused &&
        !pairing &&
        state.setupState !== 'starting' &&
        state.setupState !== 'interrupted' &&
        (!state.guidedOnly || state.managedEnrollment) &&
        state.setupState !== 'unavailable' &&
        (!state.managedEnrollment || admin) && (
          <section className="space-y-4 rounded-xl border bg-card p-4">
            <h3 className="font-semibold">Connect a phone</h3>
            {managed ? (
              <p>
                Choose who will use this phone. Kautuka will create a single-use connection key.
              </p>
            ) : ownerLogin ? (
              <p>
                Sign in to Tailscale on your own phone and approve the kautuka-mobile tag. Requires
                Android preview 0.0.2 or later.
              </p>
            ) : (
              <p className="text-muted-foreground">
                {admin
                  ? 'In Tailscale, create a single-use key tagged '
                  : 'Ask the owner for the RemoteHost address and a single-use Tailscale key tagged '}
                <code>tag:kautuka-mobile</code>. Only allow this tag to reach RemoteHost on port
                443. Never use a reusable or owner key.
              </p>
            )}
            {admin && (
              <label className="block space-y-1">
                Account for this phone
                <select
                  className="input block w-full"
                  disabled={busy}
                  value={userId}
                  onChange={(e) => {
                    setUserId(e.target.value);
                    setBrowserLogin(false);
                    setKey('');
                  }}
                >
                  <option value="">My account</option>
                  {users.map((person) => (
                    <option key={person.id} value={person.id}>
                      {person.username}
                    </option>
                  ))}
                </select>
              </label>
            )}
            {!managed && admin && !userId && (
              <Button
                type="button"
                variant="outline"
                disabled={busy}
                onClick={() => {
                  setKey('');
                  setBrowserLogin(!browserLogin);
                }}
              >
                {ownerLogin ? 'Use a single-use key' : 'Sign in to Tailscale on my phone'}
              </Button>
            )}
            {!managed && (
              <div className="grid gap-3 sm:grid-cols-2">
                <label className="space-y-1">
                  RemoteHost Tailscale IPv4 address
                  <Input
                    disabled={busy}
                    value={peer}
                    autoComplete="off"
                    placeholder="100.x.x.x"
                    onChange={(e) => setPeer(e.target.value)}
                  />
                  {!!peer && !validPeer && (
                    <span className="text-destructive">
                      Enter the 100.x address from Tailscale.
                    </span>
                  )}
                </label>
                {!ownerLogin && (
                  <label className="space-y-1">
                    Single-use Tailscale key
                    <Input
                      type="password"
                      disabled={busy}
                      autoComplete="new-password"
                      value={key}
                      onChange={(e) => setKey(e.target.value)}
                    />
                    {!!key && !validKey && (
                      <span className="text-destructive">Enter a Tailscale auth key.</span>
                    )}
                  </label>
                )}
              </div>
            )}
            {admin && (
              <label className="flex items-center gap-2">
                <input
                  type="checkbox"
                  disabled={busy}
                  checked={remote}
                  onChange={(e) => setRemote(e.target.checked)}
                />
                Send a private invitation instead of scanning here (24 hours)
              </label>
            )}
            {!managed && !ownerLogin && (
              <p className="text-muted-foreground">
                The key stays in this browser until you share the invitation. The Tailscale key has
                its own expiry.
              </p>
            )}
            <Button
              type="button"
              disabled={busy || (!managed && ((!ownerLogin && !validKey) || !validPeer))}
              onClick={invite}
            >
              {remote ? 'Create invitation' : 'Show QR code for 5 minutes'}
            </Button>
          </section>
        )}
    </div>
  );
}
