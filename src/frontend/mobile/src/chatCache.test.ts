import { native } from './gateway';
import { readChatCache, writeChatCache } from './chatCache';

jest.mock('./gateway', () => ({ native: { readChatCache: jest.fn(), writeChatCache: jest.fn() } }));
const chat = { agentId: 'agent', id: 'chat' };
const payload = JSON.stringify({ events: [] });
const read = jest.mocked(native.readChatCache);
const write = jest.mocked(native.writeChatCache);

beforeEach(() => jest.resetAllMocks());

test('forwards the precise account and chat scope and only returns an opaque candidate', async () => {
  read.mockResolvedValueOnce({ revision: 'v1', payload });
  await writeChatCache('alice', chat, 'v1', payload);
  expect(write).toHaveBeenCalledWith('alice', 'agent', 'chat', 'v1', payload);
  expect(await readChatCache('alice', chat)).toEqual({ revision: 'v1', payload });
  expect(read).toHaveBeenCalledWith('alice', 'agent', 'chat');
});

test('skips incomplete identities, invalid revisions and oversized entries', async () => {
  await readChatCache('', chat);
  await writeChatCache('alice', { ...chat, agentId: '' }, 'v1', payload);
  await writeChatCache('alice', chat, '', payload);
  await writeChatCache('alice', chat, 'v1', 'x'.repeat(524289));
  expect(read).not.toHaveBeenCalled();
  expect(write).not.toHaveBeenCalled();
  read
    .mockResolvedValueOnce({ revision: '', payload })
    .mockResolvedValueOnce({ revision: 'v1', payload: 'x'.repeat(524289) });
  expect(await readChatCache('alice', chat)).toBeUndefined();
  expect(await readChatCache('alice', chat)).toBeUndefined();
});

test('a failed key or missing cache cannot block normal chat or expose a previous result', async () => {
  read.mockRejectedValueOnce(new Error('unavailable')).mockResolvedValueOnce(null);
  write.mockRejectedValueOnce(new Error('unavailable'));
  await expect(writeChatCache('alice', chat, 'v1', payload)).resolves.toBeUndefined();
  await expect(readChatCache('alice', chat)).resolves.toBeUndefined();
  await expect(readChatCache('bob', chat)).resolves.toBeUndefined();
});
