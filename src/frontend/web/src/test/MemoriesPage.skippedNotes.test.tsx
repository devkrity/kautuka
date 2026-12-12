import { render } from '@testing-library/react';
import { screen, within } from '@testing-library/dom';
import { MemoryRouter } from 'react-router-dom';
import { expect, it, vi } from 'vitest';
import { MemoriesPage } from '@/pages/MemoriesPage';

vi.mock('@/features/settings', () => ({ useAgents: () => ({ data: [{ id: 'helper', name: 'Helper' }] }) }));
vi.mock('@/features/memories', async (original) => ({
  ...await original<typeof import('@/features/memories')>(),
  HelperMemoryPreferences: () => null,
  useMemoriesPage: () => ({
    selectedId: 'helper', factsTimeline: [], sessionIdSet: new Set(['source']),
    memoriesData: {
      sessions: [{ id: 'source', title: 'Delivery instructions', messages: [] }],
      skippedExtractions: [{ sessionId: 'source', count: 2 }, { sessionId: 'gone', count: 1 }],
    },
  }),
}));

it('shows the owner skipped candidate counts and links only accessible source conversations', () => {
  render(<MemoryRouter initialEntries={['/memories?agentId=helper']}><MemoriesPage /></MemoryRouter>);
  const notice = within(screen.getByRole('alert'));
  expect(notice.getByRole('button', { name: 'Delivery instructions' })).toBeInTheDocument();
  expect(notice.getByText(/2 notes/)).toBeInTheDocument();
  expect(notice.getByText(/1 note.*Source conversation unavailable/)).toBeInTheDocument();
});
