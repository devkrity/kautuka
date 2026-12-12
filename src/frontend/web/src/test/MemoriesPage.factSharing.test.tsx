import { act, render } from '@testing-library/react';
import { screen } from '@testing-library/dom';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, expect, it, vi } from 'vitest';
import { MemoriesPage } from '@/pages/MemoriesPage';

const api = vi.hoisted(() => ({ get: vi.fn(), put: vi.fn() }));
vi.mock('@/lib/apiClient', () => ({ apiClient: api }));
vi.mock('@/features/settings', () => ({
  useAgents: () => ({ data: [{ id: 'one', name: 'One' }, { id: 'two', name: 'Two' }] }),
}));

const dates = { createdAt: '2026-12-12T11:00:00Z', updatedAt: '2026-12-12T11:00:00Z' };
const fact = { id: 'a/b', title: 'Travel', content: 'I ride the tram.', category: 'routine', ...dates };
const checkbox = { name: /Share with my other helpers.*Travel/ };

beforeEach(() => {
  api.get.mockReset();
  api.put.mockReset();
});

it('shares and revokes one fact independently from a shared chat', async () => {
  const user = userEvent.setup();
  api.get.mockResolvedValue({ data: {
    facts: [fact, { ...fact, id: 'other', title: 'Lunch', content: 'Soup' }],
    sharedFactIds: ['other'],
    sessions: [{ id: 'chat', title: 'Plans', originator: 'chat', targetType: 'agent', targetId: 'one', ...dates }],
    sharedSessionIds: ['chat'],
  } });
  api.put.mockResolvedValue({ status: 204 });
  render(<MemoryRouter><MemoriesPage /></MemoryRouter>);
  await user.click(screen.getByRole('button', { name: 'One' }));
  const toggle = await screen.findByRole('checkbox', checkbox);
  expect(toggle).not.toBeChecked();
  await user.click(screen.getByRole('button', { name: 'Plans' }));
  await user.click(toggle);
  expect(toggle).toBeChecked();
  await user.click(toggle);
  expect(toggle).not.toBeChecked();
  expect(screen.getByRole('checkbox', { name: /Lunch/ })).toBeChecked();
  expect(screen.getByRole('checkbox', { name: /Use this chat/ })).toBeChecked();
  const route = '/memories/agents/one/facts/a%2Fb/sharing';
  expect(api.put.mock.calls).toEqual([
    [route, null, { params: { shared: true } }],
    [route, null, { params: { shared: false } }],
  ]);
});

it('keeps the confirmed setting on error and isolates a late response after switching helpers', async () => {
  const user = userEvent.setup();
  api.get.mockResolvedValue({ data: { facts: [fact] } });
  let complete!: () => void;
  const pending = new Promise<void>(resolve => { complete = resolve; });
  api.put.mockRejectedValueOnce(new Error('unavailable')).mockReturnValueOnce(pending);
  render(<MemoryRouter><MemoriesPage /></MemoryRouter>);
  await user.click(screen.getByRole('button', { name: 'One' }));
  const toggle = await screen.findByRole('checkbox', checkbox);
  await user.click(toggle);
  expect(await screen.findByRole('alert')).toHaveTextContent(/Try again/);
  expect(toggle).not.toBeChecked();
  await user.click(toggle);
  expect(toggle).toBeDisabled();
  await user.click(screen.getByRole('button', { name: 'Two' }));
  await act(async () => { complete(); });
  const other = await screen.findByRole('checkbox', checkbox);
  expect(other).not.toBeChecked();
  expect(other).toBeEnabled();
  expect(screen.queryByRole('alert')).toBeNull();
});
