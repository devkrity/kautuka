import { act, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, expect, it, vi } from 'vitest';
import { HelperMemoryPreferences } from '@/features/memories';
import { MemoriesPage } from '@/pages/MemoriesPage';

const api = vi.hoisted(() => ({ get: vi.fn(), put: vi.fn() }));
vi.mock('@/lib/apiClient', () => ({ apiClient: api }));
vi.mock('@/features/settings', () => ({
  useAgents: () => ({ data: [
    { id: 'system/one', name: 'Office', scope: 'system', ownerUserId: 'admin' },
    { id: 'two', name: 'Diary', scope: 'user' },
  ] }),
}));

const defaults = { usePersonal: true, share: false, consume: false };
const route = '/memories/agents/system%2Fone/preferences';
const dates = { createdAt: '2026-12-12T11:00:00Z', updatedAt: '2026-12-12T11:00:00Z' };
const share = 'Share memories with other helpers';
const consume = 'Use memories from other helpers';
const personal = 'Use my personal memories';
const checkbox = (name: string) => screen.getByRole('checkbox', { name });
const page = <MemoryRouter><MemoriesPage /></MemoryRouter>;

beforeEach(() => {
  vi.resetAllMocks();
  api.get.mockImplementation(async (url: string) => {
    if (url === '/memories/personal') return { data: [] };
    if (url.endsWith('/preferences')) return { data: defaults };
    return { data: {
      facts: [{ id: 'a', title: 'Travel', content: 'I ride the tram.', category: 'routine', ...dates }],
      sessions: [{ id: 'chat', title: 'Plans', originator: 'chat', targetType: 'agent', targetId: 'system/one', ...dates }],
      sharedSessionIds: ['chat'],
    } };
  });
  api.put.mockResolvedValue({ status: 204 });
});

it('saves my three independent choices on a system helper without modifying the helper or its chat grants', async () => {
  const user = userEvent.setup();
  render(page);
  await user.click(screen.getByRole('button', { name: 'Office' }));
  expect(await screen.findByRole('checkbox', { name: personal })).toBeChecked();
  expect(checkbox(share)).not.toBeChecked();
  expect(checkbox(consume)).not.toBeChecked();
  expect(screen.getAllByRole('checkbox')).toHaveLength(3);
  expect(screen.getByText(/all current and future notes/)).toBeInTheDocument();
  expect(screen.getByText('I ride the tram.')).toBeInTheDocument();
  expect(api.get).toHaveBeenCalledWith(route);
  await user.click(screen.getByRole('button', { name: 'Plans' }));
  const chat = screen.getByRole('checkbox', { name: /Share this chat/ });
  expect(chat).toBeChecked();
  await user.click(checkbox(share));
  expect(checkbox(consume)).not.toBeChecked();
  await user.click(checkbox(personal));
  await user.click(checkbox(consume));
  await user.click(checkbox(share));
  expect(chat).toBeChecked();
  expect(checkbox(consume)).toBeChecked();
  expect(checkbox(personal)).not.toBeChecked();
  expect(checkbox(share)).not.toBeChecked();
  await user.click(chat);
  expect(chat).not.toBeChecked();
  expect(api.put.mock.calls).toEqual([
    [route, { ...defaults, share: true }, { headers: { 'If-Match': '"100"' } }],
    [route, { usePersonal: false, share: true, consume: false }, { headers: { 'If-Match': '"110"' } }],
    [route, { usePersonal: false, share: true, consume: true }, { headers: { 'If-Match': '"010"' } }],
    [route, { usePersonal: false, share: false, consume: true }, { headers: { 'If-Match': '"011"' } }],
    ['/sessions/chat/history-sharing', null, { params: { shared: false } }],
  ]);
});

it('shows a chat save failure beside the original setting and reloads without retrying', async () => {
  const user = userEvent.setup();
  api.put.mockRejectedValueOnce(new Error('connection lost'));
  render(page);
  await user.click(screen.getByRole('button', { name: 'Office' }));
  await user.click(await screen.findByRole('button', { name: 'Plans' }));
  const chat = screen.getByRole('checkbox', { name: /Share this chat/ });
  await user.click(chat);
  expect(await screen.findByRole('alert')).toHaveTextContent(/confirm your change/);
  expect(chat).toBeChecked();
  expect(chat).toBeDisabled();
  expect(checkbox(share)).not.toBeChecked();
  await user.click(screen.getByRole('button', { name: 'Reload' }));
  await user.click(await screen.findByRole('button', { name: 'Plans' }));
  expect(screen.getByRole('checkbox', { name: /Share this chat/ })).toBeEnabled();
  expect(api.put).toHaveBeenCalledTimes(1);
});

it('reloads the latest choices on a conflict without replaying the attempted change', async () => {
  const user = userEvent.setup();
  api.get.mockResolvedValueOnce({ data: { ...defaults, share: true } });
  api.put.mockRejectedValueOnce({ isAxiosError: true, response: { status: 412 } });
  render(<HelperMemoryPreferences agentId="system/one" name="Office" />);
  expect(await screen.findByRole('checkbox', { name: share })).toBeChecked();
  await user.click(checkbox(consume));
  expect(await screen.findByText(/changed elsewhere/)).toBeInTheDocument();
  expect(checkbox(share)).not.toBeChecked();
  expect(checkbox(consume)).not.toBeChecked();
  expect(api.get.mock.calls).toEqual([[route], [route]]);
  expect(api.put).toHaveBeenCalledTimes(1);
});

it('keeps pending choices isolated across helper switches', async () => {
  const user = userEvent.setup();
  let complete!: () => void;
  api.put.mockReturnValueOnce(new Promise<void>(resolve => { complete = resolve; }));
  render(page);
  await user.click(screen.getByRole('button', { name: 'Office' }));
  await user.click(await screen.findByRole('checkbox', { name: share }));
  expect(checkbox(share)).not.toBeChecked();
  expect(checkbox(consume)).toBeDisabled();
  await user.click(screen.getByRole('button', { name: 'Diary' }));
  await act(async () => { complete(); });
  expect(checkbox(share)).not.toBeChecked();
  expect(checkbox(consume)).toBeEnabled();
  expect(screen.queryByText('Changes saved.')).toBeNull();
});

it('requires a successful read before changing anything and recovers from a failed save', async () => {
  const user = userEvent.setup();
  api.get.mockResolvedValueOnce({ data: { usePersonal: true } });
  api.put.mockRejectedValueOnce(new Error('unavailable'));
  render(<HelperMemoryPreferences agentId="system/one" name="Office" />);
  expect(await screen.findByRole('alert')).toHaveTextContent(/load your memory settings/);
  expect(screen.queryByRole('checkbox')).toBeNull();
  await user.click(screen.getByRole('button', { name: 'Reload' }));
  await user.click(checkbox(share));
  expect(await screen.findByRole('alert')).toHaveTextContent(/confirm your change/);
  expect(checkbox(share)).not.toBeChecked();
  expect(checkbox(share)).toBeDisabled();
  await user.click(screen.getByRole('button', { name: 'Reload' }));
  expect(checkbox(share)).toBeEnabled();
});

it('opens the linked helper directly, including IDs that need URL encoding', async () => {
  const user = userEvent.setup();
  render(<MemoryRouter initialEntries={['/memories?agentId=system%2Fone']}><MemoriesPage /></MemoryRouter>);
  expect(await screen.findByRole('checkbox', { name: personal })).toBeChecked();
  expect(screen.getByRole('button', { name: 'Office' })).toHaveAttribute('aria-pressed', 'true');
  expect(api.get).toHaveBeenCalledWith(route);
  expect(api.get).not.toHaveBeenCalledWith('/memories/personal');
  await user.click(screen.getByRole('button', { name: 'Diary' }));
  expect(await screen.findByText('Memory settings for Diary')).toBeInTheDocument();
  expect(api.get).toHaveBeenCalledWith('/memories/agents/two/preferences');
  expect(api.put).not.toHaveBeenCalled();
});

it('keeps unavailable helpers out of the editor', async () => {
  render(<MemoryRouter initialEntries={['/memories?agentId=gone']}><MemoriesPage /></MemoryRouter>);
  expect(await screen.findByText(/This helper is unavailable/)).toBeInTheDocument();
  expect(screen.queryByRole('checkbox')).toBeNull();
  expect(api.get).not.toHaveBeenCalled();
  expect(api.put).not.toHaveBeenCalled();
});
