import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, it, vi } from 'vitest';
import { OrganizationTab } from '@/features/settings/components/OrganizationTab';

const api = vi.hoisted(() => ({
  get: vi.fn(),
  post: vi.fn<(url: string, body: FormData) => Promise<unknown>>(),
  put: vi.fn<(url: string, body: FormData) => Promise<unknown>>(),
  delete: vi.fn(),
}));
vi.mock('@/lib/apiClient', () => ({ apiClient: api }));
vi.mock('@/features/settings/components/RegionalPicker', () => ({ RegionalPicker: () => null }));

const path = '/settings/organization/documents';
const policy = {
  id: 'policy-1',
  fileName: 'Expenses.pdf',
  sectionCount: 2,
  updatedAt: '2026-12-12T00:00:00Z',
  revision: 3,
};
const replacement = { ...policy, fileName: 'Travel.docx', sectionCount: 1, revision: 4 };
const list = vi.fn();

beforeEach(() => {
  vi.resetAllMocks();
  list.mockResolvedValue({ data: [policy] });
  api.get.mockImplementation(async (url: string) => {
    if (url === '/settings/organization') return { data: { organization: { name: 'Acme' } } };
    if (url === '/settings/organization/knowledge') return { data: [] };
    if (url === path) return list();
    throw new Error('Unexpected route');
  });
});

const panel = () => within(screen.getByRole('region', { name: 'Policy documents' }));
const button = (name: string) => panel().getByRole('button', { name });
const upload = () => panel().getByLabelText('New policy file');
const nextFile = () => new File(['Policy'], replacement.fileName);

async function openSettings() {
  const user = userEvent.setup({ applyAccept: false });
  render(<OrganizationTab />);
  await screen.findByLabelText('New policy file');
  return user;
}

it('lists documents alongside facts and publishes exactly one file only on explicit request', async () => {
  const user = await openSettings();
  expect(api.get).toHaveBeenCalledWith(path);
  expect(panel().getByText(/Anyone signed in/)).toHaveTextContent('extracted text');
  expect(panel().getByText('2 sections')).toBeInTheDocument();
  expect(button('Publish document')).toBeDisabled();
  await user.click(screen.getByRole('button', { name: 'Add fact' }));
  await user.type(screen.getByLabelText('Title'), 'Draft fact');
  const file = new File([new Uint8Array(2 * 1024 * 1024)], 'Leave.MD');
  api.post.mockResolvedValueOnce({ data: { ...policy, id: 'policy-2', fileName: file.name } });
  await user.upload(upload(), file);
  expect(api.post).not.toHaveBeenCalled();
  await user.click(button('Publish document'));
  expect(await panel().findByText(file.name)).toBeInTheDocument();
  expect(api.post).toHaveBeenCalledWith(path, expect.any(FormData));
  expect([...api.post.mock.calls[0][1].entries()]).toEqual([['file', file]]);
  expect(button('Publish document')).toBeDisabled();
  expect(screen.getByLabelText('Title')).toHaveValue('Draft fact');
  expect(api.put).not.toHaveBeenCalled();
});

it('replaces the selected revision and withdraws only after confirming the returned revision', async () => {
  const user = await openSettings();
  const file = nextFile();
  api.put.mockResolvedValueOnce({ data: replacement });
  api.delete.mockResolvedValueOnce({ status: 204 });
  await user.click(button('Replace Expenses.pdf'));
  expect(button('Replace document')).toBeDisabled();
  await user.upload(panel().getByLabelText(/Replacement for/), file);
  expect(api.put).not.toHaveBeenCalled();
  await user.click(button('Replace document'));
  expect(await panel().findByText('1 section')).toBeInTheDocument();
  expect(api.put).toHaveBeenCalledWith(path + '/policy-1?revision=3', expect.any(FormData));
  expect([...api.put.mock.calls[0][1].entries()]).toEqual([['file', file]]);
  expect(panel().queryByText(policy.fileName)).not.toBeInTheDocument();
  await user.click(button('Withdraw Travel.docx'));
  expect(panel().getByText(/Earlier replies/)).toBeInTheDocument();
  await user.click(button('Cancel'));
  await user.click(button('Withdraw Travel.docx'));
  expect(api.delete).not.toHaveBeenCalled();
  await user.click(button('Confirm withdrawal'));
  expect(api.delete).toHaveBeenCalledWith(path + '/policy-1?revision=4');
  expect(panel().queryByText(replacement.fileName)).not.toBeInTheDocument();
  expect(api.post).not.toHaveBeenCalled();
});

it('blocks unsupported, oversized and empty files locally and clears an invalid selection', async () => {
  const user = await openSettings();
  for (const [file, message] of [
    [new File(['content'], 'test.html'), /TXT, MD, DOCX or PDF/],
    [new File([new Uint8Array(2 * 1024 * 1024 + 1)], 'large.pdf'), /too large/],
    [new File([], 'empty.txt'), /empty/],
    [new File(['policy'], 'a'.repeat(157) + '.pdf'), /160 characters/],
  ] as const) {
    await user.upload(upload(), file);
    expect(panel().getByRole('alert')).toHaveTextContent(message);
    expect(button('Publish document')).toBeDisabled();
  }
  await user.click(button('Cancel'));
  expect(panel().queryByRole('alert')).not.toBeInTheDocument();
  expect(api.post).not.toHaveBeenCalled();
});

it.each(['replace', 'withdraw'])(
  'reloads after a stale %s without retrying the operation',
  async (action) => {
    const user = await openSettings();
    const method = action === 'replace' ? api.put : api.delete;
    method.mockRejectedValueOnce({ isAxiosError: true, response: { status: 409 } });
    list.mockResolvedValueOnce({ data: [replacement] });
    if (action === 'replace') {
      await user.click(button('Replace Expenses.pdf'));
      await user.upload(panel().getByLabelText(/Replacement for/), nextFile());
      await user.click(button('Replace document'));
    } else {
      await user.click(button('Withdraw Expenses.pdf'));
      await user.click(button('Confirm withdrawal'));
    }
    expect(await panel().findByRole('alert')).toHaveTextContent('changed or was withdrawn');
    expect(
      panel().queryByRole('button', { name: /Confirm withdrawal|Replace document/ })
    ).not.toBeInTheDocument();
    await user.click(button('Reload documents'));
    expect(await panel().findByText(replacement.fileName)).toBeInTheDocument();
    expect(method).toHaveBeenCalledTimes(1);
  }
);

it.each([
  [413, /too large/],
  [415, /TXT, MD, DOCX or PDF/],
  [422, /couldn’t read this file/],
  [503, /UTF-8/],
] as const)('explains HTTP %i and keeps the original document listed', async (status, message) => {
  const user = await openSettings();
  api.put.mockRejectedValueOnce({ isAxiosError: true, response: { status } });
  await user.click(button('Replace Expenses.pdf'));
  await user.upload(panel().getByLabelText(/Replacement for/), new File(['policy'], 'policy.txt'));
  await user.click(button('Replace document'));
  expect(await panel().findByRole('alert')).toHaveTextContent(message);
  await user.click(button('Cancel'));
  expect(button('Replace Expenses.pdf')).toBeEnabled();
});

it('rejects malformed lists and retries without disturbing the facts panel', async () => {
  const user = userEvent.setup();
  list.mockResolvedValueOnce({ data: [{ ...policy, revision: null }] });
  render(<OrganizationTab />);
  expect(await screen.findByRole('alert')).toHaveTextContent('Couldn’t load policy documents');
  expect(screen.getByRole('button', { name: 'Add fact' })).toBeEnabled();
  await user.click(button('Reload documents'));
  expect(await panel().findByText(policy.fileName)).toBeInTheDocument();
});
