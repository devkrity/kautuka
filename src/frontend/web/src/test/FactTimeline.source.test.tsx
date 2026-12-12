import { render, screen } from '@testing-library/react';
import { expect, it, vi } from 'vitest';
import { FactTimeline } from '@/features/memories/components/FactTimeline';

it.each([
  ['Tool observation', 'Observed in Acme agreement on'],
  ['Owner correction · Tool observation', 'Edited by you · Original source: Acme agreement'],
])('shows the provenance of a %s without a confidence percentage or internal call ID', (kind, expected) => {
  const note = {
    key: 'term', id: 'term', title: 'Acme agreement', summary: 'Acme pays in 30 days.',
    category: 'general', source: kind + ' · lookup · 2026-12-05T10:00:00Z · call-123 · Acme agreement',
    confidence: 1, updatedAt: null, sessionId: 'source', shared: false,
  };
  render(<FactTimeline facts={[note]} editingFactId={null} editDraft={null} savingFactId={null}
    deletingFactId={null} sessionIdSet={new Set(['source'])} onEditDraftChange={vi.fn()}
    sharingFactId={null} shareErrorFactId={null} onShareFact={vi.fn()}
    onStartEdit={vi.fn()} onCancelEdit={vi.fn()} onSaveFact={vi.fn()} onDeleteFact={vi.fn()} onOpenSession={vi.fn()} />);
  expect(screen.getByText(expected, { exact: false })).toBeInTheDocument();
  expect(screen.queryByText(/call-123|100% confidence/)).toBeNull();
  expect(screen.getByTitle('View source session')).toBeInTheDocument();
});
