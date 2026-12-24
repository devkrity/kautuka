import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
vi.mock('@/lib/authState', () => ({ getAccessToken: () => 'local-test' }));
afterEach(() => vi.unstubAllGlobals());
import { RemoteAccess } from '@/features/settings/components/RemoteAccess';

const api = vi.hoisted(() => ({
  get: vi.fn(),
  post: vi.fn(),
  put: vi.fn(),
  delete: vi.fn(),
  listUsers: vi.fn(),
}));
vi.mock('@/lib/apiClient', () => ({ apiClient: api }));
vi.mock('@/features/settings/api/settingsAdmin', () => ({ settingsAdmin: api }));

const expiresAt = new Date(Date.now() + 180000).toISOString();
const device = { id: 'phone', label: 'My Android', status: 'invited', userId: 'u2', expiresAt };
const pending = { ...device, status: 'pending', code: '021663' };
const key = 'tskey-auth-not-a-real-key';
const peer = '100.71.42.3';
const data = { enabled: true, paused: false, devices: [device] };

beforeEach(() => {
  vi.resetAllMocks();
  api.get.mockResolvedValue({ data });
  api.listUsers.mockResolvedValue({
    data: { users: [{ id: 'u2', username: 'Taylor', role: 'user', isActive: true }] },
  });
  api.post.mockResolvedValue({
    data: { id: device.id, secret: 'once', certificate: 'stub', expiresAt },
  });
});

describe('Remote access', () => {
  it.each([
    ['legacy', 'migrate'],
    ['interrupted', 'retry'],
    ['ready', 'rotate'],
  ])('reviews %s repairs separately', async (setupState, state) => {
    const user = userEvent.setup();
    api.get.mockResolvedValue({
      data: { ...data, setupState, managedEnrollment: setupState !== 'interrupted' },
    });
    const send = vi
      .fn()
      .mockResolvedValue({ ok: true, json: async () => ({ state, revision: 'c'.repeat(64) }) });
    vi.stubGlobal('fetch', send);
    render(<RemoteAccess admin />);
    await user.click(
      await screen.findByText(
        setupState === 'legacy' ? 'Migrate existing setup' : 'Repair connection'
      )
    );
    await user.type(screen.getByLabelText('Temporary API access token'), 'tskey-api-test-example');
    await user.click(screen.getByText('Check network'));
    expect(await screen.findByText('Confirm repair')).toBeTruthy();
    expect(screen.queryByLabelText(/Also remove phones/)).toBeNull();
    await user.click(screen.getByText('Cancel setup'));
    expect(send).toHaveBeenCalledTimes(1);
    expect(screen.getByText(/If you created a temporary token/)).toBeTruthy();
  });
  it.each(['shared', 'new', 'error'])(
    'checks a %s network before making changes',
    async (state) => {
      const user = userEvent.setup();
      const revision = 'a'.repeat(64);
      const token = 'tskey-api-test-example';
      api.get.mockResolvedValue({ data: { ...data, setupAvailable: true } });
      const send = vi
        .fn()
        .mockResolvedValueOnce({
          ok: state !== 'error',
          json: async () => ({ state, deviceCount: 0, revision }),
        })
        .mockResolvedValueOnce({
          ok: true,
          json: async () => ({ state: 'starting', tokenRevoked: false }),
        });
      vi.stubGlobal('fetch', send);
      render(<RemoteAccess admin />);
      await user.click(await screen.findByText('Set up Tailscale'));
      await user.type(screen.getByLabelText('Temporary API access token'), token);
      await user.click(screen.getByText('Check network'));
      expect(send).toHaveBeenCalledTimes(1);
      expect(send.mock.calls[0][0]).toEqual('/api/remote/setup');
      expect(JSON.parse((send.mock.calls[0][1] as { body: string }).body)).toMatchObject({
        token,
        apply: false,
        cleanup: false,
      });
      expect(screen.queryByDisplayValue(token)).toBeNull();
      if (state !== 'new') {
        expect(await screen.findByText(/Revoke the temporary token/)).toBeTruthy();
        expect(screen.queryByText('Configure this network')).toBeNull();
        return;
      }
      api.get.mockResolvedValue({ data: { ...data, setupState: 'starting' } });
      await user.click(screen.getByLabelText(/Also remove phones/));
      await user.click(screen.getByText('Configure this network'));
      expect(JSON.parse((send.mock.calls[1][1] as { body: string }).body)).toEqual({
        token,
        apply: true,
        revision,
        cleanup: true,
      });
      expect(await screen.findByText(/Connecting this server/)).toBeTruthy();
      expect(screen.getByText(/Revoke the temporary token in Tailscale now/)).toBeTruthy();
    }
  );
  it('offers browser enrolment only for an administrator pairing their own phone without a key', async () => {
    const user = userEvent.setup();
    render(<RemoteAccess admin />);
    await screen.findByText('Taylor');
    const login = 'Sign in to Tailscale on my phone';
    await user.type(screen.getByLabelText(/Single-use Tailscale key/), key);
    await user.click(screen.getByRole('button', { name: login }));
    expect(screen.queryByLabelText(/Single-use Tailscale key/)).toBeNull();
    await user.selectOptions(screen.getByRole('combobox'), 'u2');
    expect(screen.queryByRole('button', { name: login })).toBeNull();
    expect(screen.getByLabelText(/Single-use Tailscale key/)).toHaveValue('');
    await user.selectOptions(screen.getByRole('combobox'), '');
    await user.click(screen.getByRole('button', { name: login }));
    await user.type(screen.getByLabelText(/RemoteHost Tailscale/), peer);
    await user.click(screen.getByRole('checkbox'));
    await user.click(screen.getByRole('button', { name: 'Create invitation' }));
    await user.click(await screen.findByRole('button', { name: 'Copy invitation' }));
    const payload = (await navigator.clipboard.readText())
      .split('#')[1]!
      .replace(/-/g, '+')
      .replace(/_/g, '/');
    expect(JSON.parse(atob(payload))).toEqual({
      id: device.id,
      secret: 'once',
      certificate: 'stub',
      peer,
      enrollment: 'owner-browser',
    });
  });

  it('keeps invitations unavailable when the service is off', async () => {
    api.get.mockResolvedValue({ data: { ...data, enabled: false } });
    render(<RemoteAccess admin />);
    expect(await screen.findByText(/Remote access is off/)).toBeInTheDocument();
    expect(api.listUsers).not.toHaveBeenCalled();
    expect(screen.queryByText('Connect a phone')).not.toBeInTheDocument();
  });

  it('keeps the network key out of API calls and limits members to self pairing', async () => {
    const user = userEvent.setup();
    render(<RemoteAccess />);
    const show = await screen.findByRole('button', { name: 'Show QR code for 5 minutes' });
    expect(api.listUsers).not.toHaveBeenCalled();
    expect(screen.queryByText('Pause for everyone')).not.toBeInTheDocument();
    const address = screen.getByLabelText(/RemoteHost Tailscale/);
    await user.type(address, '192.168.1.5');
    await user.type(screen.getByLabelText(/Single-use Tailscale key/), key);
    expect(show).toBeDisabled();
    await user.clear(address);
    await user.type(address, peer);
    await user.click(show);
    expect(api.post).toHaveBeenCalledWith('/remote/invitations', { remote: false });
    expect(await screen.findByTitle('Private phone invitation')).toBeInTheDocument();
    expect(document.body.textContent).not.toContain(key);
    api.get.mockResolvedValue({ data: { ...data, devices: [pending] } });
    await user.click(screen.getByRole('button', { name: 'Refresh' }));
    expect(await screen.findByText(pending.code)).toBeInTheDocument();
    expect(screen.queryByTitle('Private phone invitation')).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Codes match, approve phone' }));
    expect(api.post).toHaveBeenCalledWith('/remote/devices/phone/approve', { code: pending.code });
  });

  it('issues remote invitations only to the selected account and copies the native URI after explicit action', async () => {
    const user = userEvent.setup();
    render(<RemoteAccess admin />);
    await screen.findByText('Taylor');
    await user.selectOptions(screen.getByRole('combobox'), 'u2');
    await user.click(screen.getByRole('checkbox'));
    await user.type(screen.getByLabelText(/RemoteHost Tailscale/), peer);
    await user.type(screen.getByLabelText(/Single-use Tailscale key/), key);
    await user.click(screen.getByRole('button', { name: 'Create invitation' }));
    expect(api.post).toHaveBeenCalledWith('/remote/invitations', { remote: true, userId: 'u2' });
    expect(await navigator.clipboard.readText()).toBe('');
    await user.click(await screen.findByRole('button', { name: 'Copy invitation' }));
    const uri = await navigator.clipboard.readText();
    expect(uri).toMatch(/^kautuka:\/\/pair#[A-Za-z0-9_-]+$/);
    const payload = uri.split('#')[1]!.replace(/-/g, '+').replace(/_/g, '/');
    expect(JSON.parse(atob(payload))).toEqual({
      id: device.id,
      secret: 'once',
      certificate: 'stub',
      peer,
      key,
    });
  });

  it('requires a second action for removal and offers no approval without a recipient code', async () => {
    const user = userEvent.setup();
    api.get.mockResolvedValue({ data: { ...data, devices: [{ ...pending, code: null }] } });
    render(<RemoteAccess admin />);
    await user.click(await screen.findByRole('button', { name: 'Cancel invitation' }));
    expect(screen.queryByText(/approve phone/)).not.toBeInTheDocument();
    expect(api.delete).not.toHaveBeenCalled();
    await user.click(screen.getByRole('button', { name: 'Confirm removal' }));
    expect(api.delete).toHaveBeenCalledWith('/remote/devices/phone');
    await waitFor(() => expect(screen.getByText('Pause for everyone')).toBeEnabled());
    await user.click(screen.getByText('Pause for everyone'));
    expect(api.put).toHaveBeenCalledWith('/remote/pause', { paused: true });
  });
});

it('creates a recipient QR with no network fields after one-time owner setup', async () => {
  const user = userEvent.setup();
  api.get.mockResolvedValue({ data: { ...data, managedEnrollment: true } });
  api.post.mockResolvedValue({
    data: { id: device.id, secret: 'once', certificate: 'stub', expiresAt, key, peer },
  });
  render(<RemoteAccess admin />);
  const selector = await screen.findByRole('combobox');
  await user.selectOptions(selector, await screen.findByRole('option', { name: 'Taylor' }));
  expect(screen.queryByLabelText(/Tailscale key/)).not.toBeInTheDocument();
  expect(screen.queryByLabelText(/RemoteHost Tailscale/)).not.toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Show QR code for 5 minutes' }));
  expect(api.post).toHaveBeenCalledWith('/remote/invitations', {
    userId: 'u2',
    remote: false,
    managed: true,
  });
  expect(await screen.findByTitle('Private phone invitation')).toBeInTheDocument();
  expect(document.body.textContent).not.toContain(key);
});

it('directs members to the owner without asking for any network setup', async () => {
  api.get.mockResolvedValue({ data: { ...data, managedEnrollment: true } });
  render(<RemoteAccess />);
  expect(await screen.findByText(/Ask the owner for a QR code/)).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: /Show QR/ })).not.toBeInTheDocument();
  expect(api.post).not.toHaveBeenCalled();
});

it('keeps a failed managed invitation private and points the owner to network access', async () => {
  const user = userEvent.setup();
  api.get.mockResolvedValue({ data: { ...data, managedEnrollment: true } });
  api.post.mockRejectedValue(new Error('private upstream diagnostic'));
  render(<RemoteAccess admin />);
  await user.click(await screen.findByRole('button', { name: /Show QR/ }));
  expect(await screen.findByText(/Check Network access for api.tailscale.com/)).toBeInTheDocument();
  expect(document.body.textContent).not.toContain('private upstream diagnostic');
  expect(screen.queryByTitle('Private phone invitation')).not.toBeInTheDocument();
});
