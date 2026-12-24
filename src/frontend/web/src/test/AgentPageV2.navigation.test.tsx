/**
 * @vitest-environment jsdom
 */
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import React from 'react';
import { createMemoryRouter, RouterProvider, useSearchParams } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';

const listSessionsForAgentMock = vi.fn();
const useAgentsMock = vi.fn();
const useCurrentUserMock = vi.fn();
const useAgentsTabMock = vi.fn();
const naradProviderPropsMock = vi.fn();
const sendUserMessageMock = vi.fn();
const createSessionMock = vi.fn();
const connectionStatusMock = vi.fn();
const attachSnapshotMock = vi.fn();
const runSummaryMock = vi.fn();
const transcriptTurnsMock = vi.fn();
const openApprovalsMock = vi.fn();
const resolveInterruptMock = vi.fn();
const stopActiveRootMock = vi.fn();
const abortLocalDeliveryMock = vi.fn();

const sharedFile = vi.hoisted(() => vi.fn());
vi.mock('@/features/chat/api/sessions', async (load) => ({
  ...await load<typeof import('@/features/chat/api/sessions')>(), fetchConversationAssetBlob: sharedFile,
}));
const downloadAgentFileMock = vi.hoisted(() => vi.fn());
const openDownloadedFileMock = vi.hoisted(() => vi.fn());
vi.mock('@/features/agent-files', () => ({
  AgentFilesPanel: () => null,
  downloadAgentFile: downloadAgentFileMock,
  openDownloadedFile: openDownloadedFileMock,
}));

vi.mock('@/features/approvals', () => ({
  HitlWorkspaceSummary: () => null,
  approvalsQueryKeys: { bySession: (id: string) => ['approvals', id] },
}));

vi.mock('@/features/settings', () => ({
  ROLE_ADMIN: 'admin',
  useAgents: () => useAgentsMock(),
  useAgentsTab: () => useAgentsTabMock(),
  useAgentToolPolicy: () => ({ data: null }),
  AgentForm: () => null,
  AgentConfigurationDialog: ({ open, mode }: { open: boolean; mode: string }) =>
    open ? <div data-testid="agent-dialog">{mode}</div> : null,
  ConfirmDeleteButton: () => null,
}));

vi.mock('@/features/auth', () => ({
  useCurrentUser: () => useCurrentUserMock(),
}));

const refreshContextUsageMock = vi.fn();
const automaticPauseMock = vi.fn(() => false);

vi.mock('@/features/chat', async (importOriginal) => {
  const actual = await importOriginal<typeof import('@/features/chat')>();
  return {
    ...actual,
    listSessionsForAgent: (...args: unknown[]) => listSessionsForAgentMock(...args),
    createSession: (...args: unknown[]) => createSessionMock(...args),
    KautukaNaradProvider: ({
      children,
      sessionId,
      agentId,
    }: {
      children: React.ReactNode;
      sessionId: string;
      agentId: string;
    }) => {
      naradProviderPropsMock({ sessionId, agentId });
      return <>{children}</>;
    },
    useKautukaNaradContext: () => ({
      connectionStatus: 'live',
      attachSnapshot: attachSnapshotMock(),
      localDeliveryPending: false,
      intents: {
        sendUserMessage: vi.fn(),
        resolveInterrupt: vi.fn(),
        stopActiveRoot: vi.fn(),
        retryTarget: vi.fn(),
        cancelGraphNode: vi.fn(),
        abortLocalDelivery: vi.fn(),
      },
    }),
    useKautukaNaradConnectionStatus: () => connectionStatusMock(),
    useKautukaNaradIntents: () => ({
      sendUserMessage: sendUserMessageMock,
      resolveInterrupt: resolveInterruptMock,
      stopActiveRoot: stopActiveRootMock,
      retryTarget: vi.fn(),
      cancelGraphNode: vi.fn(),
      abortLocalDelivery: abortLocalDeliveryMock,
    }),
    useKautukaTranscriptTurns: () => transcriptTurnsMock(),
    useKautukaPartialAssistantText: () => '',
    useKautukaNaradSelector: () => '',
    useSessionContextUsage: () => ({
      data: { estimatedTokens: 12000, windowTokens: 32000, thresholdPercent: 80, autoSuspended: automaticPauseMock() },
      refetch: refreshContextUsageMock,
    }),
    useKautukaRunSummary: () => runSummaryMock(),
    useKautukaOpenInterrupts: () => [],
    useKautukaMergedOpenInterrupts: () => openApprovalsMock() ?? [],
    useKautukaActiveRootGraph: () => ({ graph: null, resyncRequired: false }),
    useKautukaConnectionView: () => ({ lastError: null, resyncRequired: false, sessionGap: false }),
    useKautukaComposerLocked: () => false,
    useSessionAssets: () => ({ data: [] }),
    ExecutionGraphPanel: () => null,
    ActivityLedger: () => null,
    RunTraceInspector: () => null,
    SessionQueue: () => null,
  };
});

function SessionProbe() {
  const [searchParams] = useSearchParams();
  return <div data-testid="session-id">{searchParams.get('sessionId') ?? 'none'}</div>;
}

function createAgentsTabMock() {
  return {
    agents: [
      { id: 'agent-1', name: 'Agent One', scope: 'user', ownerUserId: 'user-1' },
      { id: 'agent-2', name: 'Agent Two', scope: 'user', ownerUserId: 'user-1' },
    ],
    models: [],
    mcpServers: [],
    skills: [],
    personaDefinitions: { styles: [], tones: [], verbosity_levels: [] },
    organizationDefaults: null,
    getAgentToolMode: vi.fn(),
    setAgentToolMode: vi.fn(),
    patchAgent: vi.fn(),
    getConnectorMode: vi.fn(() => 'off'),
    setConnectorMode: vi.fn(),
    getToolMode: vi.fn(() => 'off'),
    setToolMode: vi.fn(),
    toggleToolPanel: vi.fn(),
    isToolPanelOpen: vi.fn(() => false),
    saveAgent: vi.fn(),
    removeAgent: vi.fn(),
    savingId: null,
    startCreate: vi.fn(),
    draftAgent: null,
  };
}

describe('AgentPageV2 deep-link and navigation', () => {
  it('shows remaining decisions and offers no actions for a member missing its approval ID', async () => {
    const pack = { interruptId: 'group', size: 3 };
    const member = { toolName: 'lookup', toolType: 'mcp', decision: 'pending', requestedAt: '',
      actions: [{ label: 'Approve', value: 'approve' }] };
    openApprovalsMock.mockReturnValue([
      { ...member, id: '', toolCallId: 'call-2', pack: { ...pack, position: 1 } },
      { ...member, id: 'request-3', toolCallId: 'call-3', pack: { ...pack, position: 2 } },
    ]);
    resolveInterruptMock.mockResolvedValue({ status: 'accepted' });
    const { AgentPageV2 } = await import('@/pages/AgentPageV2');
    const router = createMemoryRouter(
      [{ path: '/workspace/:agentId', element: <AgentPageV2 /> }],
      { initialEntries: ['/workspace/agent-1?sessionId=session-1'] },
    );
    render(<RouterProvider router={router} />);
    expect(await screen.findByText('Waiting for 2 more decisions before the helper can continue.')).toBeVisible();
    const unavailable = screen.getByRole('region', { name: 'Unavailable approval for lookup' });
    expect(unavailable).toHaveTextContent('This request cannot be answered because its approval ID is missing.');
    expect(within(unavailable).queryByRole('button')).toBeNull();
    await userEvent.click(screen.getByRole('button', { name: 'Approve' }));
    expect(resolveInterruptMock).toHaveBeenCalledWith({ interruptId: 'request-3', decision: 'approve' });
  });
  it('stops the paused reply from its unavailable approval card without resolving an approval or sending the draft', async () => {
    openApprovalsMock.mockReturnValue([{ id: '', runId: 'paused-root', toolName: 'lookup', decision: 'pending' }]);
    runSummaryMock.mockReturnValue({ activeRootRunId: 'paused-root', isRunning: true, nestedRuns: [] });
    stopActiveRootMock.mockResolvedValue({ status: 'accepted' });
    const { AgentPageV2 } = await import('@/pages/AgentPageV2');
    const router = createMemoryRouter(
      [{ path: '/workspace/:agentId', element: <AgentPageV2 /> }],
      { initialEntries: ['/workspace/agent-1?sessionId=session-1'] },
    );
    render(<RouterProvider router={router} />);
    const unavailable = await screen.findByRole('region', { name: 'Unavailable approval for lookup' });
    const composer = screen.getByRole('textbox', { name: '' });
    await userEvent.type(composer, 'retry this later');
    expect(unavailable).toHaveTextContent('Stop this reply, then retry your message.');
    await userEvent.click(within(unavailable).getByRole('button', { name: 'Stop reply' }));
    expect(stopActiveRootMock).toHaveBeenCalledExactlyOnceWith({ runId: 'paused-root' });
    await waitFor(() => expect(abortLocalDeliveryMock).toHaveBeenCalledTimes(1));
    expect(resolveInterruptMock).not.toHaveBeenCalled();
    expect(sendUserMessageMock).not.toHaveBeenCalled();
    expect(composer).toHaveValue('retry this later');
  });
  it.each([undefined, 'earlier-root'])('does not offer to stop a different active reply for card run %s', async (runId) => {
    openApprovalsMock.mockReturnValue([{ id: '', runId, toolName: 'lookup', decision: 'pending' }]);
    runSummaryMock.mockReturnValue({ activeRootRunId: 'new-root', isRunning: true, nestedRuns: [] });
    const { AgentPageV2 } = await import('@/pages/AgentPageV2');
    const router = createMemoryRouter(
      [{ path: '/workspace/:agentId', element: <AgentPageV2 /> }],
      { initialEntries: ['/workspace/agent-1?sessionId=session-1'] },
    );
    render(<RouterProvider router={router} />);
    const unavailable = await screen.findByRole('region', { name: 'Unavailable approval for lookup' });
    expect(within(unavailable).queryByRole('button')).toBeNull();
    expect(stopActiveRootMock).not.toHaveBeenCalled();
  });
  it.each(['rejected', 'network'])(
    'preserves the draft on %s admission failure',
    async (failure) => {
      if (failure === 'network')
        sendUserMessageMock.mockRejectedValueOnce(new Error('Network unavailable'));
      else
        sendUserMessageMock.mockResolvedValueOnce({
          status: 'conflict',
          detail: 'Thread projection revision is stale.',
        });
      const { AgentPageV2 } = await import('@/pages/AgentPageV2');
      const router = createMemoryRouter(
        [{ path: '/workspace/:agentId', element: <AgentPageV2 /> }],
        { initialEntries: ['/workspace/agent-1?sessionId=session-1'] }
      );
      render(<RouterProvider router={router} />);
      const composer = await screen.findByRole('textbox', { name: '' });
      await userEvent.type(composer, 'keep this prompt{Enter}');
      await waitFor(() => expect(sendUserMessageMock).toHaveBeenCalledTimes(1));
      expect(composer).toHaveValue('keep this prompt');
      expect(await screen.findByRole('alert')).toHaveTextContent(
        failure === 'network' ? 'Network unavailable' : 'Thread projection revision is stale.'
      );
    }
  );

  it('compacts from the button without sending the draft', async () => {
    automaticPauseMock.mockReturnValue(true);
    sendUserMessageMock.mockResolvedValueOnce({ status: 'accepted', detail: 'Recent exchanges were kept in full.' });
    const { AgentPageV2 } = await import('@/pages/AgentPageV2');
    const router = createMemoryRouter(
      [{ path: '/workspace/:agentId', element: <AgentPageV2 /> }],
      { initialEntries: ['/workspace/agent-1?sessionId=session-1'] }
    );
    render(<RouterProvider router={router} />);
    const composer = await screen.findByRole('textbox', { name: '' });
    await userEvent.type(composer, 'keep this draft');
    const compact = await screen.findByRole('button', { name: 'Compact conversation' });
    expect(compact).toHaveAccessibleDescription(/38% of context used.*12,000 of 32,000 tokens.*80%/);
    expect(compact).toHaveAccessibleDescription(/Automatic compaction paused.*compact and resume/);
    refreshContextUsageMock.mockClear();
    await userEvent.click(compact);
    expect(refreshContextUsageMock).toHaveBeenCalled();
    automaticPauseMock.mockReturnValue(false);
    expect(sendUserMessageMock).toHaveBeenCalledWith('/compact', []);
    expect(composer).toHaveValue('keep this draft');
    expect(await screen.findByText('Recent exchanges were kept in full.')).toBeVisible();
  });

  it('keeps the draft pending and clears it only after queue acceptance', async () => {
    let accept!: (value: { status: 'accepted' }) => void;
    sendUserMessageMock.mockReturnValueOnce(
      new Promise((resolve) => {
        accept = resolve;
      })
    );
    const { AgentPageV2 } = await import('@/pages/AgentPageV2');
    const router = createMemoryRouter([{ path: '/workspace/:agentId', element: <AgentPageV2 /> }], {
      initialEntries: ['/workspace/agent-1?sessionId=session-1'],
    });
    render(<RouterProvider router={router} />);
    const composer = await screen.findByRole('textbox', { name: '' });
    await userEvent.type(composer, 'queue this prompt{Enter}{Enter}');
    expect(composer).toHaveValue('queue this prompt');
    expect(sendUserMessageMock).toHaveBeenCalledTimes(1);
    await act(async () => {
      accept({ status: 'accepted' });
    });
    await waitFor(() => expect(composer).toHaveValue(''));
  });

  beforeEach(() => {
    stopActiveRootMock.mockReset();
    abortLocalDeliveryMock.mockReset();
    openApprovalsMock.mockReset();
    resolveInterruptMock.mockReset();
    listSessionsForAgentMock.mockReset();
    naradProviderPropsMock.mockReset();
    sendUserMessageMock.mockReset();
    createSessionMock.mockReset();
    connectionStatusMock.mockReturnValue('live');
    attachSnapshotMock.mockReturnValue({ live: true, attached: true });
    runSummaryMock.mockReturnValue({ activeRootRunId: null, isRunning: false, nestedRuns: [] });
    transcriptTurnsMock.mockReturnValue([]);
    useAgentsMock.mockReturnValue({
      data: [
        { id: 'agent-1', name: 'Agent One', scope: 'user', ownerUserId: 'user-1' },
        { id: 'agent-2', name: 'Agent Two', scope: 'user', ownerUserId: 'user-1' },
      ],
      isLoading: false,
    });
    useCurrentUserMock.mockReturnValue({ data: { role: 'admin', id: 'user-1' } });
    useAgentsTabMock.mockReturnValue(createAgentsTabMock());
    listSessionsForAgentMock.mockImplementation(async (agentId: string) => [
      {
        id: agentId === 'agent-1' ? 'session-1' : 'session-2',
        targetType: 'agent',
        targetId: agentId,
        title: 'Session',
        updatedAt: '2026-08-04T00:00:00.000Z',
        createdAt: '2026-08-04T00:00:00.000Z',
        messages: [],
        compacted: false,
      },
    ]);
  });

  it('opens the create dialog for a non-admin instead of leaving the workspace', async () => {
    useCurrentUserMock.mockReturnValue({ data: { role: 'user', id: 'user-2' } });
    const { AgentPageV2 } = await import('@/pages/AgentPageV2');
    const router = createMemoryRouter(
      [
        { path: '/workspace/:agentId', element: <AgentPageV2 /> },
        { path: '/dashboard', element: <div>Dashboard</div> },
        { path: '/settings', element: <div>Settings</div> },
      ],
      { initialEntries: ['/workspace/agent-1?sessionId=session-1'] }
    );

    render(<RouterProvider router={router} />);
    await screen.findByRole('button', { name: 'Files' });
    expect(screen.queryByRole('button', { name: 'Configure agent' })).not.toBeInTheDocument();
    await userEvent.click(await screen.findByRole('button', { name: 'New Agent' }));

    expect(screen.getByTestId('agent-dialog')).toHaveTextContent('create');
    expect(router.state.location.pathname).toBe('/workspace/agent-1');
  });

  it('downloads a generated file by its authenticated name and keeps the preview separate', async () => {
    const { AgentPageV2 } = await import('@/pages/AgentPageV2');
    const user = userEvent.setup();
    const blob = new Blob(['Field notes']);
    sharedFile.mockResolvedValue(blob);
    const fileName = 'Field notes.txt';
    const path = 'view-files/b7c7d2d3f312/' + fileName;
    downloadAgentFileMock.mockResolvedValue({ blob, fileName });
    transcriptTurnsMock.mockReturnValue([{
      id: 'turn', sequence: 1, user: null, rootRunId: 'run', activityEntries: [],
      assistant: { id: 'answer', content: '[Save notes](sandbox:/mnt/files/Field%20notes.txt)', timestamp: '2026-08-04T00:00:00.000Z' },
      views: [{ viewId: 'view', title: 'Notes', blocks: [
        { type: 'file', role: 'primary', name: fileName, path },
        { type: 'file', role: 'primary', name: 'Live.txt', assetId: 'asset-live' },
        { type: 'file', role: 'primary', name: 'Missing.txt' },
      ] }],
    }]);
    const create = vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:notes');
    const revoke = vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => undefined);
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
    try {
      const router = createMemoryRouter([{ path: '/workspace/:agentId', element: <AgentPageV2 /> }], {
        initialEntries: ['/workspace/agent-1?sessionId=session-1'],
      });
      render(<RouterProvider router={router} />);
      await user.click(await screen.findByRole('button', { name: 'Download Field notes.txt' }));
      expect(downloadAgentFileMock).toHaveBeenCalledWith('agent-1', path);
      expect(create).toHaveBeenCalledWith(blob);
      expect(click.mock.contexts[0]).toMatchObject({ download: fileName, href: 'blob:notes' });
      expect(revoke).toHaveBeenCalledWith('blob:notes');
      expect(openDownloadedFileMock).not.toHaveBeenCalled();
      expect(screen.getByRole('button', { name: 'Download Missing.txt' })).toBeDisabled();
      await user.click(screen.getByText(fileName));
      expect(openDownloadedFileMock).toHaveBeenCalledWith(blob, fileName);
      await user.click(screen.getByRole('button', { name: 'Save notes' }));
      expect(downloadAgentFileMock).toHaveBeenLastCalledWith('agent-1', path);
      expect(click).toHaveBeenCalledTimes(2);
      expect(click.mock.contexts[1]).toMatchObject({ download: fileName, href: 'blob:notes' });
      await user.click(screen.getByRole('button', { name: 'Download Live.txt' }));
      expect(sharedFile).toHaveBeenCalledWith('/api/sessions/session-1/assets/asset-live');
    } finally {
      click.mockRestore();
      create.mockRestore();
      revoke.mockRestore();
    }
  });

  it('leaves ambiguous, unavailable and out-of-turn sandbox references as plain labels', async () => {
    const { AgentPageV2 } = await import('@/pages/AgentPageV2');
    downloadAgentFileMock.mockClear();
    const file = (name: string, role = 'primary', folder = 'abcdef123456') => ({
      type: 'file', role, name, path: 'view-files/' + folder + '/' + name,
    });
    const labels = {
      earlier: 'files/old.docx',
      duplicate: 'files/twice.pdf',
      source: 'files/input.txt',
      unavailable: 'files/missing.txt',
      wrongCase: 'files/NEW.txt',
      unsafePath: 'files/unsafe.txt',
      traversal: 'files/../files/new.txt',
      encoded: 'files/%2e%2e%2fnew.txt',
      malformed: 'files/%E0.txt',
      fragment: 'files/new.txt#here',
      query: 'files/new.txt?copy=1',
      unknown: 'other/new.txt',
    };
    const content = Object.entries(labels).map(([label, path]) =>
      '[' + label + '](sandbox:/mnt/' + path + ')'
    ).join(' ') + ' [site](https://example.org/guide) [script](javascript:alert)';
    const turn = { sequence: 1, user: null, rootRunId: 'run', activityEntries: [] };
    transcriptTurnsMock.mockReturnValue([
      {
        ...turn, id: 'old', rootRunId: 'old-run',
        assistant: { id: 'first', content: 'Earlier', timestamp: '2026-08-04T00:00:00.000Z' },
        views: [{ viewId: 'old', title: 'Prior file', blocks: [file('old.docx')] }],
      },
      {
        ...turn, id: 'new', sequence: 2,
        assistant: { id: 'second', content, timestamp: '2026-08-04T00:01:00.000Z' },
        views: [
          { viewId: 'a', title: 'A', blocks: [
            file('twice.pdf'), file('input.txt', 'source'), file('new.txt'),
            { ...file('missing.txt'), path: null }, { ...file('unsafe.txt'), path: 'attachments/unsafe.txt' },
          ] },
          { viewId: 'b', title: 'B', blocks: [file('twice.pdf', 'primary', '123456abcdef')] },
        ],
      },
    ]);
    const router = createMemoryRouter([{ path: '/workspace/:agentId', element: <AgentPageV2 /> }], {
      initialEntries: ['/workspace/agent-1?sessionId=session-1'],
    });
    render(<RouterProvider router={router} />);
    const site = await screen.findByRole('link', { name: 'site' });
    expect(site).toHaveAttribute('href', 'https://example.org/guide');
    const message = site.closest('.chat-markdown')!;
    expect(message).toHaveTextContent(Object.keys(labels).join(' '));
    expect(message.querySelector('button')).toBeNull();
    expect(message.querySelector('a[href^="sandbox:"], a[href^="javascript:"]')).toBeNull();
    expect(message.querySelectorAll('a')).toHaveLength(2);
    expect(downloadAgentFileMock).not.toHaveBeenCalled();
  });

  it('preserves requested sessionId on initial /workspace/:agentId deep link', async () => {
    const { AgentPageV2 } = await import('@/pages/AgentPageV2');

    const router = createMemoryRouter([{ path: '/workspace/:agentId', element: <AgentPageV2 /> }], {
      initialEntries: ['/workspace/agent-1?sessionId=session-1'],
    });

    render(<RouterProvider router={router} />);

    await waitFor(() => expect(listSessionsForAgentMock).toHaveBeenCalledWith('agent-1'));
    await waitFor(() =>
      expect(naradProviderPropsMock).toHaveBeenCalledWith(
        expect.objectContaining({ sessionId: 'session-1', agentId: 'agent-1' })
      )
    );
    // First test in the file pays the cold import of the AgentPageV2 module graph,
    // which exceeds the default timeout when the full suite runs in parallel.
  }, 15000);

  it('follows browser back/forward sessionId query updates', async () => {
    const { AgentPageV2 } = await import('@/pages/AgentPageV2');

    const router = createMemoryRouter(
      [
        {
          path: '/workspace/:agentId',
          element: (
            <>
              <AgentPageV2 />
              <SessionProbe />
            </>
          ),
        },
      ],
      {
        initialEntries: [
          '/workspace/agent-1?sessionId=session-1',
          '/workspace/agent-1?sessionId=session-2',
        ],
        initialIndex: 1,
      }
    );

    render(<RouterProvider router={router} />);

    await waitFor(() => expect(screen.getByTestId('session-id')).toHaveTextContent('session-2'));
    await waitFor(() =>
      expect(naradProviderPropsMock).toHaveBeenCalledWith(
        expect.objectContaining({ sessionId: 'session-2', agentId: 'agent-1' })
      )
    );
  });

  it('does not let an older session-list response change a newer selection', async () => {
    const { AgentPageV2 } = await import('@/pages/AgentPageV2');
    const sessions = ['session-1', 'session-2'].map((id) => ({
      id, targetType: 'agent', targetId: 'agent-1', title: id,
      updatedAt: '2026-08-04T00:00:00.000Z', createdAt: '2026-08-04T00:00:00.000Z',
      messages: [], compacted: false,
    }));
    let resolveOld!: (value: typeof sessions) => void;
    const oldResponse = new Promise<typeof sessions>((resolve) => { resolveOld = resolve; });
    listSessionsForAgentMock.mockReset();
    listSessionsForAgentMock.mockResolvedValueOnce(sessions).mockReturnValueOnce(oldResponse).mockResolvedValue(sessions);
    const router = createMemoryRouter([{ path: '/workspace/:agentId', element: <AgentPageV2 /> }], {
      initialEntries: ['/workspace/agent-1?sessionId=session-1'],
    });
    render(<RouterProvider router={router} />);
    const second = await screen.findByRole('button', { name: /session-2/i });
    await userEvent.click(second);
    await waitFor(() => expect(router.state.location.search).toContain('sessionId=session-2'));
    await userEvent.click(screen.getByRole('button', { name: /session-1/i }));
    await waitFor(() => expect(router.state.location.search).toContain('sessionId=session-1'));
    await act(async () => { resolveOld(sessions); await oldResponse; });
    await waitFor(() => expect(screen.getByRole('button', { name: /session-1/i })).toHaveAttribute('aria-current', 'page'));
    expect(router.state.location.search).toContain('sessionId=session-1');
  });

  it('preserves a cross-agent deep link while the target session list loads', async () => {
    const { AgentPageV2 } = await import('@/pages/AgentPageV2');
    const makeSession = (id: string, targetId: string) => ({ id, targetType: 'agent', targetId, title: id,
      updatedAt: '2026-08-04T00:00:00.000Z', createdAt: '2026-08-04T00:00:00.000Z', messages: [], compacted: false });
    let resolveTarget!: (value: ReturnType<typeof makeSession>[]) => void;
    const targetSessions = new Promise<ReturnType<typeof makeSession>[]>((resolve) => { resolveTarget = resolve; });
    listSessionsForAgentMock.mockImplementation((agentId: string) =>
      agentId === 'agent-1' ? Promise.resolve([makeSession('session-1', agentId)]) : targetSessions);
    const router = createMemoryRouter([{ path: '/workspace/:agentId', element: <AgentPageV2 /> }], {
      initialEntries: ['/workspace/agent-1?sessionId=session-1'],
    });
    render(<RouterProvider router={router} />);
    await waitFor(() => expect(naradProviderPropsMock).toHaveBeenCalledWith(expect.objectContaining({ agentId: 'agent-1', sessionId: 'session-1' })));
    naradProviderPropsMock.mockClear();
    await act(async () => { await router.navigate('/workspace/agent-2?sessionId=session-3'); });
    expect(router.state.location.search).toBe('?sessionId=session-3');
    await act(async () => { resolveTarget([makeSession('session-2', 'agent-2'), makeSession('session-3', 'agent-2')]); await targetSessions; });
    await waitFor(() => expect(naradProviderPropsMock).toHaveBeenCalledWith(expect.objectContaining({ agentId: 'agent-2', sessionId: 'session-3' })));
    expect(naradProviderPropsMock).not.toHaveBeenCalledWith(expect.objectContaining({ agentId: 'agent-2', sessionId: 'session-1' }));
    expect(router.state.location.search).toBe('?sessionId=session-3');
  });

  it('does not present replayed historical activity as a live run during initial history loading', async () => {
    const { AgentPageV2 } = await import('@/pages/AgentPageV2');
    connectionStatusMock.mockReturnValue('attaching');
    attachSnapshotMock.mockReturnValue({ live: false, attached: true, backfilling: true });
    runSummaryMock.mockReturnValue({ activeRootRunId: 'old-run', isRunning: true, nestedRuns: [] });
    transcriptTurnsMock.mockReturnValue([{
      id: 'old-turn', sequence: 1,
      user: { id: 'old-message', content: 'Historical question', timestamp: '2026-08-04T00:00:00.000Z', attachmentIds: [] },
      assistant: null, rootRunId: 'old-run', activityEntries: [], views: [],
    }]);
    const router = createMemoryRouter([{ path: '/workspace/:agentId', element: <AgentPageV2 /> }], {
      initialEntries: ['/workspace/agent-1?sessionId=session-1'],
    });
    render(<RouterProvider router={router} />);
    expect(await screen.findByText('Syncing session history…')).toBeInTheDocument();
    expect(screen.getByText('Loading history')).toBeInTheDocument();
    expect(screen.queryByText('Working')).not.toBeInTheDocument();
    expect(screen.queryByText('Historical question')).not.toBeInTheDocument();
    expect(screen.queryByTestId('turn-working-placeholder')).not.toBeInTheDocument();
  });

  it('auto-selects the target agent session when switching agents in the tree', async () => {
    const { AgentPageV2 } = await import('@/pages/AgentPageV2');

    const router = createMemoryRouter([{ path: '/workspace/:agentId', element: <AgentPageV2 /> }], {
      initialEntries: ['/workspace/agent-1?sessionId=session-1'],
    });

    render(<RouterProvider router={router} />);

    await waitFor(() => expect(listSessionsForAgentMock).toHaveBeenCalledWith('agent-1'));

    await userEvent.click(await screen.findByRole('button', { name: 'Agent Two' }));

    await waitFor(() => expect(listSessionsForAgentMock).toHaveBeenCalledWith('agent-2'));
    await waitFor(() =>
      expect(naradProviderPropsMock).toHaveBeenCalledWith(
        expect.objectContaining({ sessionId: 'session-2', agentId: 'agent-2' })
      )
    );
    expect(naradProviderPropsMock).not.toHaveBeenCalledWith(
      expect.objectContaining({ sessionId: 'session-1', agentId: 'agent-2' })
    );
    expect(
      screen.queryByText(/Choose a session from the sidebar|Create a new session from the sidebar/i)
    ).not.toBeInTheDocument();
  });

  it('creates a new session from the agent tree', async () => {
    const { AgentPageV2 } = await import('@/pages/AgentPageV2');

    const router = createMemoryRouter([{ path: '/workspace/:agentId', element: <AgentPageV2 /> }], {
      initialEntries: ['/workspace/agent-1?sessionId=session-1'],
    });

    render(<RouterProvider router={router} />);

    await waitFor(() =>
      expect(naradProviderPropsMock).toHaveBeenCalledWith(
        expect.objectContaining({ sessionId: 'session-1', agentId: 'agent-1' })
      )
    );

    createSessionMock.mockResolvedValueOnce({
      id: 'session-new',
      targetType: 'agent',
      targetId: 'agent-1',
      title: '[Chat] New Chat',
      updatedAt: '2026-08-04T00:00:00.000Z',
      createdAt: '2026-08-04T00:00:00.000Z',
      messages: [],
      compacted: false,
    });
    await userEvent.click(await screen.findByRole('button', { name: 'New session' }));

    await waitFor(() =>
      expect(naradProviderPropsMock).toHaveBeenCalledWith(
        expect.objectContaining({ sessionId: 'session-new', agentId: 'agent-1' })
      )
    );
  });

  it('auto-selects first session when soft-navigating to /workspace from another page', async () => {
    const { AgentPageV2 } = await import('@/pages/AgentPageV2');

    const router = createMemoryRouter(
      [
        { path: '/dashboard', element: <div>Dashboard</div> },
        { path: '/workspace', element: <AgentPageV2 /> },
        { path: '/workspace/:agentId', element: <AgentPageV2 /> },
      ],
      { initialEntries: ['/dashboard'] }
    );

    render(<RouterProvider router={router} />);

    await router.navigate('/workspace');

    await waitFor(() => expect(listSessionsForAgentMock).toHaveBeenCalledWith('agent-1'));
    await waitFor(() =>
      expect(naradProviderPropsMock).toHaveBeenCalledWith(
        expect.objectContaining({ sessionId: 'session-1', agentId: 'agent-1' })
      )
    );
  });

  it('auto-selects first session when soft-navigating to /workspace/:agentId without sessionId', async () => {
    const { AgentPageV2 } = await import('@/pages/AgentPageV2');

    const router = createMemoryRouter(
      [
        { path: '/dashboard', element: <div>Dashboard</div> },
        { path: '/workspace/:agentId', element: <AgentPageV2 /> },
      ],
      { initialEntries: ['/dashboard'] }
    );

    render(<RouterProvider router={router} />);

    await router.navigate('/workspace/agent-2');

    await waitFor(() => expect(listSessionsForAgentMock).toHaveBeenCalledWith('agent-2'));
    await waitFor(() =>
      expect(naradProviderPropsMock).toHaveBeenCalledWith(
        expect.objectContaining({ sessionId: 'session-2', agentId: 'agent-2' })
      )
    );
    expect(naradProviderPropsMock).not.toHaveBeenCalledWith(
      expect.objectContaining({ sessionId: 'session-1', agentId: 'agent-2' })
    );
    expect(
      screen.queryByText(
        /Choose a session from the sidebar|Create a new session from the sidebar/i
      )
    ).not.toBeInTheDocument();
  });

  it('auto-selects session when client-navigating between agent URLs without the dropdown', async () => {
    const { AgentPageV2 } = await import('@/pages/AgentPageV2');

    const router = createMemoryRouter([{ path: '/workspace/:agentId', element: <AgentPageV2 /> }], {
      initialEntries: ['/workspace/agent-1?sessionId=session-1'],
    });

    render(<RouterProvider router={router} />);

    await waitFor(() =>
      expect(naradProviderPropsMock).toHaveBeenCalledWith(
        expect.objectContaining({ sessionId: 'session-1', agentId: 'agent-1' })
      )
    );

    naradProviderPropsMock.mockClear();
    await router.navigate('/workspace/agent-2');

    await waitFor(() => expect(listSessionsForAgentMock).toHaveBeenCalledWith('agent-2'));
    await waitFor(() =>
      expect(naradProviderPropsMock).toHaveBeenCalledWith(
        expect.objectContaining({ sessionId: 'session-2', agentId: 'agent-2' })
      )
    );
    expect(naradProviderPropsMock).not.toHaveBeenCalledWith(
      expect.objectContaining({ sessionId: 'session-1', agentId: 'agent-2' })
    );
    expect(
      screen.queryByText(
        /Choose a session from the sidebar|Create a new session from the sidebar/i
      )
    ).not.toBeInTheDocument();
  });

  it('canonicalizes /workspace onto the first agent without dropping sessionId', async () => {
    const { AgentPageV2 } = await import('@/pages/AgentPageV2');

    const router = createMemoryRouter(
      [
        { path: '/workspace', element: <AgentPageV2 /> },
        { path: '/workspace/:agentId', element: <AgentPageV2 /> },
      ],
      { initialEntries: ['/workspace?sessionId=session-1'] }
    );

    render(<RouterProvider router={router} />);

    await waitFor(() => expect(router.state.location.pathname).toBe('/workspace/agent-1'));
    expect(router.state.location.search).toBe('?sessionId=session-1');
  });

  it('does not snap back to the first agent after an agents-list refetch', async () => {
    const { AgentPageV2 } = await import('@/pages/AgentPageV2');

    function WorkspaceHarness() {
      const [generation, setGeneration] = React.useState(0);
      useAgentsMock.mockReturnValue({
        data: [
          { id: 'agent-1', name: `Agent One ${generation}` },
          { id: 'agent-2', name: `Agent Two ${generation}` },
        ],
        isLoading: false,
      });
      return (
        <>
          <button type="button" onClick={() => setGeneration((current) => current + 1)}>
            refetch-agents
          </button>
          <AgentPageV2 />
        </>
      );
    }

    const router = createMemoryRouter(
      [
        { path: '/workspace', element: <WorkspaceHarness /> },
        { path: '/workspace/:agentId', element: <WorkspaceHarness /> },
      ],
      { initialEntries: ['/workspace'] }
    );
    const user = userEvent.setup();

    render(<RouterProvider router={router} />);

    await waitFor(() => expect(router.state.location.pathname).toBe('/workspace/agent-1'));
    await user.click(await screen.findByRole('button', { name: 'Agent Two 0' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/workspace/agent-2'));
    expect(await screen.findByRole('button', { name: 'Agent Two 0' })).toHaveAttribute('aria-current', 'page');

    await user.click(screen.getByRole('button', { name: 'refetch-agents' }));

    expect(await screen.findByRole('button', { name: 'Agent Two 1' })).toHaveAttribute('aria-current', 'page');
    expect(router.state.location.pathname).toBe('/workspace/agent-2');
  });
});
