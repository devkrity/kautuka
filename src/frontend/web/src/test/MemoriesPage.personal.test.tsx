import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { MemoriesPage } from '@/pages/MemoriesPage';

const api = vi.hoisted(() => ({ get: vi.fn(), put: vi.fn(), post: vi.fn(), delete: vi.fn() }));
const useAgents = vi.hoisted(() => vi.fn());
vi.mock('@/lib/apiClient', () => ({ apiClient: api }));
vi.mock('@/features/settings', () => ({ useAgents }));

const helper = { id: 'a/b', name: 'Diary' };
const fact = {
  id: 'breakfast#1', title: 'Tea', category: 'preference', content: 'I prefer jasmine tea with breakfast.',
  createdAt: '2026-12-11T00:00:00Z', updatedAt: '2026-12-12T06:00:00.1234567+10:00',
};
const personal = { ...fact, targetType: 'user', id: 'copy/1' };
const conflict = { isAxiosError: true, response: { status: 409 } };
const page = <MemoryRouter><MemoriesPage /></MemoryRouter>;

beforeEach(() => {
  vi.resetAllMocks();
  useAgents.mockReturnValue({ data: [helper] });
  api.get.mockImplementation((path: string) => Promise.resolve({
    data: path === '/memories/personal' ? [] : path.endsWith('/preferences')
      ? { usePersonal: true, share: false, consume: false } : { facts: [fact] },
  }));
});
afterEach(() => { vi.restoreAllMocks(); });

it('saves a separate copy of the exact version displayed and leaves sharing unchanged', async () => {
  const user = userEvent.setup();
  api.post.mockResolvedValue({ status: 204 });
  render(page);
  expect(await screen.findByText(/To keep a personal memory/)).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Diary' }));
  await user.click(await screen.findByRole('button', { name: /Save a personal copy.*Tea/ }));
  expect(api.post).toHaveBeenCalledWith('/memories/agents/a%2Fb/facts/breakfast%231/personal',
    null, { params: { updatedAt: fact.updatedAt } });
  expect(await screen.findByRole('status')).toHaveTextContent(/Saved to Personal memories/);
  expect(screen.getByRole('checkbox', { name: /Share memories with other helpers/ })).not.toBeChecked();
  expect(api.put).not.toHaveBeenCalled();
  api.get.mockResolvedValueOnce({ data: [personal] });
  await user.click(screen.getByRole('button', { name: 'Personal memories' }));
  expect(await screen.findByText(personal.content)).toBeInTheDocument();
  expect(screen.queryByRole('checkbox')).toBeNull();
  expect(screen.queryByText(/confidence|session deleted/)).toBeNull();
});

it('edits and deletes the private copy with no helper remaining', async () => {
  const user = userEvent.setup();
  useAgents.mockReturnValue({ data: [] });
  const content = 'I prefer mint tea.';
  api.get.mockResolvedValueOnce({ data: [personal] }).mockResolvedValueOnce({
    data: [{ ...personal, content, updatedAt: '2026-12-13T06:00:00Z' }],
  });
  api.put.mockResolvedValue({ status: 204 });
  api.delete.mockResolvedValue({ status: 204 });
  render(page);
  await user.click(await screen.findByTitle('Edit personal memory'));
  const field = screen.getByLabelText('Content');
  await user.clear(field);
  await user.type(field, content);
  await user.click(screen.getByRole('button', { name: 'Save' }));
  expect(api.put).toHaveBeenCalledWith('/memories/personal/copy%2F1', {
    title: fact.title, category: fact.category, updatedAt: fact.updatedAt, content,
  });
  expect(await screen.findByText(content)).toBeInTheDocument();
  expect(api.get.mock.calls).toEqual([['/memories/personal'], ['/memories/personal']]);
  const confirm = vi.spyOn(globalThis, 'confirm').mockReturnValueOnce(false).mockReturnValueOnce(true);
  await user.click(screen.getByTitle('Delete personal memory'));
  expect(confirm).toHaveBeenCalledWith(expect.stringMatching(/Other notes and earlier replies/));
  expect(api.delete).not.toHaveBeenCalled();
  await user.click(screen.getByTitle('Delete personal memory'));
  expect(api.delete).toHaveBeenCalledWith('/memories/personal/copy%2F1');
  expect(screen.queryByText(content)).toBeNull();
});

it('explains a stale or duplicate copy and reloads the helper note for review', async () => {
  const user = userEvent.setup();
  api.post.mockRejectedValueOnce(conflict);
  render(page);
  await user.click(screen.getByRole('button', { name: 'Diary' }));
  await user.click(await screen.findByRole('button', { name: /Save a personal copy/ }));
  expect(await screen.findByRole('alert')).toHaveTextContent(/changed or is already/);
  api.get.mockResolvedValueOnce({ data: { facts: [{ ...fact, content: 'I prefer coffee.' }] } });
  await user.click(screen.getByRole('button', { name: 'Reload' }));
  expect(await screen.findByText('I prefer coffee.')).toBeInTheDocument();
  expect(screen.queryByRole('alert')).toBeNull();
  expect(api.post).toHaveBeenCalledTimes(1);
});

it('keeps a conflicting edit visible until the owner requests the latest version', async () => {
  const user = userEvent.setup();
  api.get.mockResolvedValueOnce({ data: [personal] });
  api.put.mockRejectedValueOnce(conflict);
  render(page);
  await user.click(await screen.findByTitle('Edit personal memory'));
  await user.type(screen.getByLabelText('Content'), ' No sugar.');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  expect(await screen.findByRole('alert')).toHaveTextContent(/memory changed/);
  expect(screen.getByLabelText('Content')).toHaveValue(personal.content + ' No sugar.');
  expect(api.get).toHaveBeenCalledTimes(1);
  expect(api.put).toHaveBeenCalledTimes(1);
});

it('replaces the duplicated title of an explicit note when its content changes', async () => {
  const user = userEvent.setup();
  api.get.mockResolvedValueOnce({ data: [{ ...personal, title: personal.content }] });
  api.put.mockResolvedValue({ status: 204 });
  render(page);
  await user.click(await screen.findByTitle('Edit personal memory'));
  const content = 'I now prefer coffee.';
  await user.clear(screen.getByLabelText('Content'));
  await user.type(screen.getByLabelText('Content'), content);
  await user.click(screen.getByRole('button', { name: 'Save' }));
  expect(api.put).toHaveBeenCalledWith('/memories/personal/copy%2F1', {
    title: content, content, category: personal.category, updatedAt: personal.updatedAt,
  });
});
