import { act, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import MemorySearchSection from '@/features/settings/components/MemorySearchSection';

const getAdvancedSettings = vi.hoisted(() => vi.fn());
vi.mock('@/features/settings/api/settingsAdmin', () => ({
  settingsAdmin: {
    getAdvancedSettings,
    listModels: async () => ({
      data: { models: [{ id: 'search', modelName: 'embeddinggemma:300m' }] },
    }),
  },
}));

function response(offer: string, enabled: boolean) {
  return {
    data: {
      memory: {
        embeddingModelId: 'search',
        embeddingsEnabled: true,
        embeddingStatus: 'ready',
        organizationEmbeddingOffer: offer,
        organizationEmbeddingDestination: 'example.test',
        organizationEmbeddingStatus: enabled ? 'ready' : 'off',
      },
    },
  };
}

const checkbox = () => screen.getByRole('checkbox', { name: /organization policies/ });

async function open(saved: string, draft = saved) {
  const onDocumentConsent = vi.fn();
  getAdvancedSettings.mockResolvedValue(response('original', Boolean(saved)));
  await act(async () => {
    render(
      <MemorySearchSection
        enabled
        modelId="search"
        saving={false}
        onSelect={vi.fn()}
        savedDocumentConsent={saved}
        documentConsent={draft}
        onDocumentConsent={onDocumentConsent}
      />
    );
  });
  return onDocumentConsent;
}

beforeEach(() => {
  vi.useFakeTimers();
  getAdvancedSettings.mockReset();
});

afterEach(() => {
  vi.useRealTimers();
});

it.each([true, false])(
  'shows live access after another admin sets consent to %s',
  async (enabled) => {
    const change = await open(enabled ? '' : 'original');
    expect(checkbox()).toBeEnabled();
    getAdvancedSettings.mockResolvedValue(response('new-offer', enabled));
    await act(async () => {
      await vi.advanceTimersByTimeAsync(5000);
    });
    if (enabled) expect(checkbox()).toBeChecked();
    else expect(checkbox()).not.toBeChecked();
    expect(checkbox()).toBeDisabled();
    expect(checkbox()).toHaveAccessibleDescription(/changed elsewhere.*Reload settings/);
    expect(screen.queryByText('Save changes to apply your choice.')).not.toBeInTheDocument();
    expect(change).not.toHaveBeenCalled();
  }
);

it('keeps a local draft through polls and flags a stale approval without replacing it', async () => {
  const change = await open('', 'original');
  await act(async () => {
    await vi.advanceTimersByTimeAsync(5000);
  });
  expect(checkbox()).toBeEnabled();
  expect(checkbox()).toBeChecked();
  expect(screen.getByText('Save changes to apply your choice.')).toBeInTheDocument();
  getAdvancedSettings.mockResolvedValue(response('changed-offer', false));
  await act(async () => {
    await vi.advanceTimersByTimeAsync(5000);
  });
  expect(checkbox()).toBeDisabled();
  expect(checkbox()).not.toBeChecked();
  expect(checkbox()).toHaveAccessibleDescription(/changed elsewhere and is now off/);
  expect(change).not.toHaveBeenCalled();
});
