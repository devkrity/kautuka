import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, it, vi } from 'vitest';
import { OrganizationTab } from '@/features/settings/components/OrganizationTab';

const api = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn(), put: vi.fn(), delete: vi.fn() }));
vi.mock('@/lib/apiClient', () => ({ apiClient: api }));
vi.mock('@/features/settings/components/RegionalPicker', () => ({ RegionalPicker: () => null }));
vi.mock('@/features/settings/components/OrganizationDocuments', () => ({
  OrganizationDocuments: () => null,
}));

const profile = '/settings/organization';
const path = profile + '/knowledge';
const fact = {
  id: 'fact-1',
  title: 'Office hours',
  content: 'We open at 8.',
  updatedAt: '2026-12-10T00:00:00Z',
  revision: 3,
};
const conflict = { isAxiosError: true, response: { status: 409 } };

beforeEach(() => {
  vi.resetAllMocks();
  api.get.mockResolvedValueOnce({ data: { organization: { name: 'Acme', industry: null } } });
});

const button = (name: string) => screen.getByRole('button', { name });
const title = () => screen.getByLabelText('Title');
const details = () => screen.getByLabelText('Details');

it('publishes only on request and keeps profile drafts separate from organization knowledge', async () => {
  const user = userEvent.setup();
  api.get.mockResolvedValueOnce({ data: [] });
  api.post.mockResolvedValueOnce({ data: fact });
  render(<OrganizationTab />);
  await user.click(await screen.findByRole('button', { name: 'Add fact' }));
  expect(api.get).toHaveBeenCalledWith(path);
  expect(screen.getByText(/Anyone signed in can get these facts/)).toBeInTheDocument();
  await user.type(screen.getByLabelText('Organization name'), ' Group');
  await user.type(title(), '   ');
  await user.type(details(), fact.content);
  expect(button('Publish')).toBeDisabled();
  await user.type(title(), fact.title);
  await user.clear(details());
  await user.type(details(), '   ');
  expect(button('Publish')).toBeDisabled();
  await user.type(details(), fact.content);
  expect(api.post).not.toHaveBeenCalled();
  expect(api.put).not.toHaveBeenCalled();
  await user.click(button('Publish'));
  expect(await screen.findByText(fact.content)).toBeInTheDocument();
  expect(api.post).toHaveBeenCalledWith(path, { title: fact.title, content: fact.content });
  expect(api.put).not.toHaveBeenCalled();
  expect(screen.getByLabelText('Organization name')).toHaveValue('Acme Group');
  expect(button('Save profile')).toBeEnabled();
});

it('applies UTF-16 field limits and discards a cancelled draft without publishing', async () => {
  const user = userEvent.setup();
  api.get.mockResolvedValueOnce({ data: [] });
  render(<OrganizationTab />);
  await user.click(await screen.findByRole('button', { name: 'Add fact' }));
  await user.click(title());
  await user.paste('📆'.repeat(61));
  expect(title()).toHaveValue('📆'.repeat(60));
  await user.click(details());
  await user.paste('📆'.repeat(1001));
  expect(details()).toHaveValue('📆'.repeat(1000));
  expect(button('Publish')).toBeEnabled();
  await user.click(button('Cancel'));
  expect(api.post).not.toHaveBeenCalled();
  expect(button('Add fact')).toBeEnabled();
});

it('edits against the displayed revision and confirms deletion against the returned revision', async () => {
  const user = userEvent.setup();
  const updated = { ...fact, content: 'We open at 9.', revision: 4 };
  api.get.mockResolvedValueOnce({ data: [fact] });
  api.put.mockResolvedValueOnce({ data: updated });
  api.delete.mockResolvedValueOnce({ status: 204 });
  render(<OrganizationTab />);
  await user.click(await screen.findByRole('button', { name: 'Edit Office hours' }));
  expect(button('Save changes')).toBeDisabled();
  await user.clear(details());
  await user.type(details(), updated.content);
  expect(api.put).not.toHaveBeenCalled();
  await user.click(button('Save changes'));
  expect(await screen.findByText(updated.content)).toBeInTheDocument();
  expect(api.put).toHaveBeenCalledWith(path + '/fact-1', {
    title: fact.title,
    content: updated.content,
    revision: 3,
  });
  await user.click(button('Delete Office hours'));
  expect(api.delete).not.toHaveBeenCalled();
  await user.click(button('Cancel'));
  expect(api.delete).not.toHaveBeenCalled();
  await user.click(button('Delete Office hours'));
  await user.click(button('Confirm delete'));
  expect(api.delete).toHaveBeenCalledWith(path + '/fact-1?revision=4');
  await waitFor(() => expect(screen.queryByText(updated.content)).not.toBeInTheDocument());
  expect(button('Add fact')).toBeEnabled();
});

it.each(['edit', 'delete'])(
  'requires a reload after a stale %s without retrying the write',
  async (action) => {
    const user = userEvent.setup();
    api.get
      .mockResolvedValueOnce({ data: [fact] })
      .mockResolvedValueOnce({ data: [{ ...fact, content: 'Closed today.', revision: 4 }] });
    api.put.mockRejectedValueOnce(conflict);
    api.delete.mockRejectedValueOnce(conflict);
    render(<OrganizationTab />);
    await screen.findByText(fact.title);
    if (action === 'edit') {
      await user.click(button('Edit Office hours'));
      await user.type(details(), ' Except Friday.');
      await user.click(button('Save changes'));
    } else {
      await user.click(button('Delete Office hours'));
      await user.click(button('Confirm delete'));
    }
    expect(await screen.findByRole('alert')).toHaveTextContent('changed or was deleted');
    if (action === 'edit') expect(details()).toHaveValue(fact.content + ' Except Friday.');
    await user.click(button('Reload facts'));
    expect(await screen.findByText('Closed today.')).toBeInTheDocument();
    expect(action === 'edit' ? api.put : api.delete).toHaveBeenCalledTimes(1);
  }
);

it('rejects malformed responses without disabling the organization profile', async () => {
  const user = userEvent.setup();
  api.get
    .mockResolvedValueOnce({ data: [{ ...fact, revision: null }] })
    .mockResolvedValueOnce({ data: [fact] });
  render(<OrganizationTab />);
  expect(await screen.findByRole('alert')).toHaveTextContent('Couldn’t load');
  expect(screen.queryByText(fact.content)).not.toBeInTheDocument();
  await user.type(screen.getByLabelText('Organization name'), ' Group');
  expect(button('Save profile')).toBeEnabled();
  await user.click(button('Try again'));
  expect(await screen.findByText(fact.content)).toBeInTheDocument();
});
