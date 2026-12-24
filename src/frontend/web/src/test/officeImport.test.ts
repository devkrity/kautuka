import { importMcpbConnectorBundle } from '@/features/connectors/api/connectors';
import { apiClient } from '@/lib/apiClient';
import { expect, it, vi } from 'vitest';

vi.mock('@/lib/apiClient', () => ({ apiClient: { post: vi.fn() } }));

it('keeps validation details while treating a rejected import as failed', async () => {
  vi.mocked(apiClient.post).mockResolvedValue({
    status: 400,
    data: { outcome: 'success', serverId: 'kautuka-office', message: 'Package proxy unavailable' },
  });
  const result = await importMcpbConnectorBundle(new File(['test'], 'test.mcpb'));
  expect(result).toMatchObject({
    outcome: 'failed',
    serverId: 'kautuka-office',
    message: 'Package proxy unavailable',
    connector: null,
  });
  const validate = vi.mocked(apiClient.post).mock.calls[0][2]?.validateStatus;
  expect(validate?.(400)).toBe(true);
  expect(validate?.(403)).toBe(false);
  expect(validate?.(500)).toBe(false);
});
