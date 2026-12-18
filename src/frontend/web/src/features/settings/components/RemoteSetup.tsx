import { useEffect, useRef, useState } from 'react';
import { ShieldCheck } from 'lucide-react';
import { getAccessToken } from '@/lib/authState';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';

const keys = 'https://login.tailscale.com/admin/settings/keys';
const expired = 'Setup expired. Revoke the temporary token in Tailscale before trying again.';

export function RemoteSetup({
  refresh,
  available,
  mode,
}: {
  refresh: () => Promise<void>;
  available: boolean;
  mode?: string;
}) {
  const repair = ['legacy', 'ready', 'interrupted', 'unavailable'].includes(mode ?? '');
  const [plan, setPlan] = useState('');
  const [open, setOpen] = useState(false);
  const [revision, setRevision] = useState('');
  const [cleanup, setCleanup] = useState(false);
  const [notice, setNotice] = useState('');
  const [busy, setBusy] = useState(false);
  const secret = useRef('');
  const input = useRef<HTMLInputElement>(null);
  const pending = useRef<AbortController | null>(null);
  const deadline = useRef(0);

  function clear() {
    pending.current?.abort();
    pending.current = null;
    secret.current = '';
    if (input.current) input.current.value = '';
    deadline.current = 0;
    setRevision('');
    setCleanup(false);
    setBusy(false);
  }

  useEffect(() => {
    function forget() {
      secret.current = '';
      pending.current?.abort();
      pending.current = null;
    }
    function leave() {
      forget();
      setOpen(false);
      setBusy(false);
      setRevision('');
      setCleanup(false);
    }
    window.addEventListener('pagehide', leave);
    return () => {
      forget();
      window.removeEventListener('pagehide', leave);
    };
  }, []);

  useEffect(() => {
    if (!revision) return;
    const id = window.setTimeout(
      () => {
        clear();
        setNotice(expired);
      },
      Math.max(0, deadline.current - Date.now())
    );
    return () => window.clearTimeout(id);
  }, [revision]);

  async function submit() {
    if (pending.current) return;
    const apply = Boolean(revision);
    if (apply && Date.now() >= deadline.current) {
      clear();
      setNotice(expired);
      return;
    }
    if (!apply) {
      secret.current = input.current?.value.trim() ?? '';
      if (input.current) input.current.value = '';
    }
    if (!/^tskey-api-[a-zA-Z0-9]+-[a-zA-Z0-9_-]+$/.test(secret.current)) {
      clear();
      setNotice(
        'Use a temporary Tailscale API access token. Phone keys cannot configure a network.'
      );
      return;
    }
    const controller = new AbortController();
    pending.current = controller;
    setBusy(true);
    setNotice('');
    try {
      const bearer = getAccessToken();
      if (!bearer) throw new Error();
      const body = JSON.stringify({ token: secret.current, apply, revision, cleanup });
      if (apply) secret.current = '';
      const response = await fetch('/api/remote/setup', {
        method: 'POST',
        mode: 'same-origin',
        credentials: 'same-origin',
        redirect: 'error',
        cache: 'no-store',
        signal: controller.signal,
        body,
        headers: { Authorization: 'Bearer ' + bearer, 'Content-Type': 'application/json' },
      });
      if (!response.ok && response.status === 409 && repair && !apply) {
        clear();
        setNotice(
          'Cannot verify this installation. Check the original network, server identity, access rules and previous client. Revoke the temporary token. No changes were made.'
        );
        return;
      }
      if (!response.ok) throw new Error();
      const result = (await response.json()) as {
        state: string;
        revision?: unknown;
        deviceCount?: unknown;
        tokenRevoked?: unknown;
      };
      if (controller.signal.aborted) return;
      if (apply) {
        if (!['starting', 'ready'].includes(result?.state)) throw new Error();
        clear();
        setNotice(
          result.tokenRevoked === true
            ? 'Setup accepted. Tailscale confirmed token removal. Refresh to check the connection.'
            : 'Setup accepted. Revoke the temporary token in Tailscale now. Refresh to check the connection.'
        );
        setOpen(false);
        await refresh();
      } else if (result?.state === 'shared' || result?.state === 'blocked') {
        clear();
        setNotice(
          'This network already has devices, credentials or custom rules. Nothing was changed. Revoke the temporary token and use a dedicated network or manual setup.'
        );
      } else if (
        (repair
          ? ['migrate', 'retry', 'rotate'].includes(result?.state)
          : ['new', 'compatible'].includes(result?.state) && result.deviceCount === 0) &&
        typeof result.revision === 'string' &&
        /^[a-f0-9]{64}$/.test(result.revision)
      ) {
        deadline.current = Date.now() + 300000;
        setPlan(result.state);
        setRevision(result.revision);
      } else throw new Error();
    } catch {
      if (!controller.signal.aborted) {
        clear();
        setNotice(
          apply
            ? 'Setup could not be confirmed. Revoke the temporary token and check for new keys or policy changes in Tailscale before retrying.'
            : 'Could not check the network. Revoke the temporary token, check administrator permissions and allow api.tailscale.com in Network access.'
        );
      }
    } finally {
      if (pending.current === controller) {
        pending.current = null;
        setBusy(false);
      }
    }
  }

  if (!available)
    return notice ? (
      <p role="status">
        {notice}{' '}
        <a className="underline" href={keys} target="_blank" rel="noopener noreferrer">
          Open Tailscale keys
        </a>
      </p>
    ) : null;
  return (
    <section className="space-y-3 rounded-xl border bg-card p-4" aria-label="Guided network setup">
      <h3 className="flex items-center gap-2 font-semibold">
        <ShieldCheck className="size-4" />
        {repair ? 'Tailscale connection' : 'Set up automatic phone invitations'}
      </h3>
      {!open ? (
        <>
          <p>
            {repair
              ? mode === 'interrupted'
                ? 'The server did not finish joining. Check the original network to retry enrollment.'
                : 'Keep your current network and paired phones when replacing a connection credential.'
              : 'Connect a dedicated Tailscale network once. Everyone can then join with a QR code or private invitation.'}
          </p>
          <Button
            type="button"
            onClick={() => {
              setOpen(true);
              setNotice('');
            }}
          >
            {repair
              ? mode === 'legacy'
                ? 'Migrate existing setup'
                : 'Repair connection'
              : 'Set up Tailscale'}
          </Button>
        </>
      ) : (
        <>
          {!revision ? (
            <>
              <p>
                Sign in as the owner of {repair ? 'the original' : 'a new, empty'} Tailscale
                network. Create an administrator API access token with the shortest available
                lifetime. It grants full administrative access during setup.
              </p>
              <label className="block">
                Temporary API access token
                <Input
                  ref={input}
                  type="password"
                  autoComplete="off"
                  spellCheck={false}
                  maxLength={512}
                  disabled={busy}
                />
              </label>
              <p className="text-muted-foreground">
                The first step only checks the network. Keep the token private.
              </p>
            </>
          ) : (
            <>
              {['retry', 'migrate', 'rotate'].includes(plan) ? (
                <p>
                  {plan === 'retry'
                    ? 'Kautuka will replace the expired server enrollment key. The network policy and saved client will stay in place.'
                    : 'Server verified. Kautuka will save a replacement credential in CredentialsHost. Access rules and paired phones stay unchanged. After testing invitations, revoke the previous client in Tailscale and retire any old credential file.'}
                </p>
              ) : (
                <>
                  <p>
                    Empty network verified. Kautuka will configure access so phones can reach only
                    this server on TCP 443, register the server and store a credential for issuing
                    phone keys and reading device inventory.
                  </p>
                  <label className="flex items-start gap-2">
                    <input
                      type="checkbox"
                      disabled={busy}
                      checked={cleanup}
                      onChange={(e) => setCleanup(e.target.checked)}
                    />
                    Also remove phones from Tailscale automatically
                  </label>
                  <p className="text-muted-foreground">
                    Automatic removal needs Tailscale Premium or Enterprise and grants device
                    administration and custom attribute access. Otherwise, remove network devices in
                    Tailscale after revoking access here.
                  </p>
                </>
              )}
              <p>
                Confirm within five minutes. Kautuka will try to revoke the temporary token after
                setup.
              </p>
            </>
          )}
          <div className="flex flex-wrap gap-2">
            <Button type="button" disabled={busy} onClick={() => void submit()}>
              {busy
                ? 'Working…'
                : revision
                  ? repair
                    ? 'Confirm repair'
                    : 'Configure this network'
                  : 'Check network'}
            </Button>
            <Button
              type="button"
              variant="outline"
              disabled={busy && !!revision}
              onClick={() => {
                clear();
                setOpen(false);
                setNotice('If you created a temporary token, revoke it in Tailscale.');
              }}
            >
              Cancel setup
            </Button>
          </div>
        </>
      )}
      {(open || notice) && (
        <a className="inline-block underline" href={keys} target="_blank" rel="noopener noreferrer">
          Open Tailscale keys
        </a>
      )}
      {notice && <p role="status">{notice}</p>}
    </section>
  );
}
