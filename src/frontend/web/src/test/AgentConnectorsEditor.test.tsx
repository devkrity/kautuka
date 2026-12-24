import { Tabs } from '@/components/ui/tabs';
import type { Connector } from '@/features/connectors';
import { AgentConnectorsEditor } from '@/features/settings/components/AgentConnectorsEditor';
import type { AgentSettingsEntry } from '@/features/settings/types/settingsTypes';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';

vi.mock('@/features/connectors', async (importOriginal) => {
  const actual = await importOriginal<typeof import('@/features/connectors')>();
  return {
    ...actual,
    useConnectorOAuth: () => ({ data: undefined, isLoading: false }),
    useConnectorCredentials: () => ({ data: undefined, isLoading: false }),
  };
});

function createAgent(overrides: Partial<AgentSettingsEntry> = {}): AgentSettingsEntry {
  return {
    id: 'agent-1',
    name: 'Family Assistant',
    modelId: 'model-1',
    ownerUserId: 'owner-1',
    canAcknowledgeNotices: true,
    systemPrompt: '',
    superExecMode: 'disabled',
    mcpBindings: [
      { connectorId: 'secret-bundle', context: 'OwnContextWithAgentFiles' },
      { connectorId: 'plain-bundle', context: 'OwnContextWithEditableAgentFiles' },
    ],
    skillAttachments: [],
    persona: { temperature: 0.3, style: 'default', tone: 'friendly', verbosity: 'normal' },
    toolExposure: { exposedAsTool: false, description: '', invocationTimeoutSeconds: 60 },
    notices: [
      "Connector Secret Bundle now runs separately for safety. It can still read the agent's files but can't change them.",
    ],
    session: {
      historyEnabled: true,
      maxHistoryRuns: 5,
      summariesEnabled: true,
      memoryFactExtractionEnabled: true,
    },
    sandbox: {
      enabled: true,
      allowedLanguages: [],
      maxMemory: '512m',
      maxTimeout: 30,
    },
    ...overrides,
  };
}

function createBundleConnector(id: string, name: string, envKeys: string[]): Connector {
  return {
    id,
    name,
    description: '',
    iconUrl: '',
    presetId: null,
    transport: 'container',
    httpUrl: null,
    containerImage: 'example/bundle:latest',
    containerCommand: 'node',
    containerArgs: ['server.js'],
    containerSidecarName: null,
    bundlePath: `/bundles/${id}.mcpb`,
    serverType: 'node',
    readinessTimeoutSeconds: 30,
    jitCooldownSeconds: 600,
    healthcheckUrl: null,
    healthcheckIntervalMilliseconds: null,
    mcpProtocolVersion: null,
    enabled: true,
    isInternalSystemConnector: false,
    toolCount: 1,
    toolNames: ['read_notes'],
    envKeys,
    requiresCredentialReentry: false,
    usesCredentials: envKeys.length > 0,
    scope: 'user',
    ownerUserId: 'owner-1',
    createdAt: '2026-01-01T00:00:00Z',
    updatedAt: '2026-01-01T00:00:00Z',
  };
}

describe('AgentConnectorsEditor connector file access', () => {
  it('offers the same three file permissions for plain and credentialed connectors', () => {
    const agent = createAgent();
    agent.builtInTools = [{ group: '@built-in', name: 'send_file_to_chat', label: 'Send files', description: 'Share a copy' }];
    const changeTool = vi.fn();
    const onPatch = vi.fn<(updater: (previous: AgentSettingsEntry) => AgentSettingsEntry) => void>();
    const connectors = [
      createBundleConnector('secret-bundle', 'Secret Bundle', ['API_TOKEN']),
      createBundleConnector('plain-bundle', 'Plain Bundle', []),
    ];

    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <Tabs value="connectors">
          <AgentConnectorsEditor
            agent={agent}
            agents={[agent]}
            connectors={connectors}
            selectionEnabled
            selectionMessage=""
            isToolPanelOpen={() => true}
            getConnectorMode={() => 'on'}
            getToolMode={() => 'on'}
            getAgentToolMode={() => 'off'}
            onPatch={onPatch}
            onModeChange={vi.fn()}
            onTogglePanel={vi.fn()}
            onToolModeChange={changeTool}
            onAgentToolModeChange={vi.fn()}
          />
        </Tabs>
      </QueryClientProvider>
    );

    screen.getByText('Ask me first').click();
    expect(changeTool).toHaveBeenCalledWith('@built-in', 'send_file_to_chat', 'ask');
    expect(
      screen.getByText(
        "Connector Secret Bundle now runs separately for safety. It can still read the agent's files but can't change them."
      )
    ).toBeInTheDocument();
    expect(screen.getByText(/Can edit or delete working files/)).toBeInTheDocument();
    expect(onPatch).not.toHaveBeenCalled();
    expect(screen.queryByRole('button', { name: 'Within Agent Sandbox' })).toBeNull();
    for (const name of ['No access', 'Can read', 'Can edit']) {
      expect(screen.getAllByRole('button', { name })).toHaveLength(2);
    }
    fireEvent.click(screen.getByRole('button', { name: 'Dismiss after saving' }));
    const acknowledged = onPatch.mock.calls[0]?.[0](agent);
    expect(acknowledged?.acknowledgedNotices).toEqual(agent.notices);
    expect(acknowledged?.notices).toEqual(agent.notices);
  });
  it('keeps the notice visible while acknowledgement is waiting to be saved and gives non-owners no dismiss button', () => {
    const queryClient = new QueryClient();
    const props = {
      agents: [], connectors: [], selectionEnabled: true, selectionMessage: '',
      isToolPanelOpen: () => false, getConnectorMode: () => 'off' as const, getToolMode: () => 'off' as const,
      getAgentToolMode: () => 'off' as const, onPatch: vi.fn(), onModeChange: vi.fn(), onTogglePanel: vi.fn(),
      onToolModeChange: vi.fn(), onAgentToolModeChange: vi.fn(),
    };
    const agent = createAgent();
    const { rerender } = render(<QueryClientProvider client={queryClient}><Tabs value="connectors">
      <AgentConnectorsEditor {...props} agent={{ ...agent, acknowledgedNotices: agent.notices ?? [] }} />
    </Tabs></QueryClientProvider>);
    expect(screen.getByText(/Save your changes to dismiss this notice/)).toBeInTheDocument();
    expect(screen.getByText(/Connector Secret Bundle now runs separately/)).toBeInTheDocument();
    rerender(<QueryClientProvider client={queryClient}><Tabs value="connectors">
      <AgentConnectorsEditor {...props} agent={{ ...agent, canAcknowledgeNotices: false }} />
    </Tabs></QueryClientProvider>);
    expect(screen.queryByRole('button', { name: /Dismiss after saving/ })).not.toBeInTheDocument();
    expect(screen.getByText(/The agent's owner will see this notice/)).toBeInTheDocument();
  });

});
