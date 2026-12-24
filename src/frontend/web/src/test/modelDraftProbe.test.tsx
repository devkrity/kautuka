import { act, renderHook, waitFor } from '@testing-library/react';
import { expect, it, vi } from 'vitest';
import { useModelsTab } from '@/features/settings/hooks/useModelsTab';

const api = vi.hoisted(() => ({
  listModels: vi.fn().mockResolvedValue({ data: { models: [] } }),
  listProviders: vi.fn().mockResolvedValue({ data: { providers: [{ id: 'test-p' }] } }),
  discoverModels: vi.fn().mockResolvedValue({ data: { models: [] } }),
  probeModelCandidate: vi.fn(),
  saveModel: vi.fn(),
  probeModel: vi.fn(),
}));

vi.mock('@/features/settings', () => ({ settingsAdmin: api }));

it('checks the current draft without saving, rediscovery or stale results', async () => {
  const { result } = renderHook(() => useModelsTab());
  await waitFor(() => expect(result.current.loading).toBe(false));
  await act(async () => result.current.startCreate());
  act(() => result.current.setForm({ ...result.current.form, modelName: 'demo' }));
  let finish!: (value: unknown) => void;
  const pending = new Promise<unknown>((resolve) => {
    finish = resolve;
  });
  api.probeModelCandidate.mockReturnValueOnce(pending);
  let check!: Promise<void>;
  act(() => {
    check = result.current.probeDraft();
  });
  expect(api.probeModelCandidate).toHaveBeenCalledWith({ providerId: 'test-p', modelName: 'demo' });
  act(() => result.current.setForm({ ...result.current.form, modelName: 'changed' }));
  await act(async () => {
    finish({ data: { capabilities: { streaming: true } } });
    await check;
  });
  expect(result.current.formCapabilities).toBeNull();
  api.probeModelCandidate.mockResolvedValueOnce({ data: { capabilities: { streaming: true } } });
  await act(async () => result.current.probeDraft());
  expect(result.current.formCapabilities?.streaming).toBe(true);
  expect(api.discoverModels).toHaveBeenCalledTimes(1);
  expect(api.saveModel).not.toHaveBeenCalled();
  expect(api.probeModel).not.toHaveBeenCalled();
});
