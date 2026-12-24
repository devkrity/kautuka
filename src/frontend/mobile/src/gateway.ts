import { collectSessions, createSessionClient, type NaradSessionRecord } from '@devkrity/narad';
import { NativeModules } from 'react-native';
import type { Decision, Session } from './client';

export type Wire = {
  streamDiagnostics?: boolean;
  streamTiming(sequence: number, timestamp: number): void;
  background(enabled: boolean): void;
  privacySettings(): Promise<{ alerts: boolean; connectionAlerts?: boolean }>;
  notifyEvent(kind: string): void;
  request(method: string, path: string, body: string): Promise<{ status: number; body: string }>;
  restore(): Promise<boolean>;
  readChatCache(
    owner: string,
    agent: string,
    session: string,
  ): Promise<{ revision: string; payload: string } | null>;
  writeChatCache(
    owner: string,
    agent: string,
    session: string,
    revision: string,
    payload: string,
  ): Promise<void>;
  rememberAsk(pairing: string | null, agent: string, session: string): void;
  pendingCode(): Promise<string | null>;
  pair(link: string): Promise<string>;
  disconnect(): Promise<void>;
  turnId(owner: string, agent: string, session: string, request: string): Promise<string>;
  requestId(): Promise<string>;
  saveMemoryPreferences(path: string, version: string, body: string): Promise<number>;
  upload(path: string): Promise<string | null>;
  download(path: string, name: string): Promise<void>;
  watch(path: string, streamId: string): Promise<void>;
  stop(streamId: string): void;
};

export const native = NativeModules.Kautuka as Wire;
export const narad = '/api/narad/v1';
export const enc = encodeURIComponent;

export class ApiError extends Error {
  constructor(readonly status: number) {
    super('Request failed');
  }
}

export async function request<T>(
  path: string,
  body?: unknown,
  method = body === undefined ? 'GET' : 'POST',
): Promise<T> {
  const response = await native.request(method, path, body === undefined ? '' : JSON.stringify(body));
  if (response.status < 200 || response.status >= 300) throw new ApiError(response.status);
  return (response.body ? JSON.parse(response.body) : undefined) as T;
}

export type Account = {
  id: string;
  username: string;
  displayName?: string;
  role: string;
  canImportConnectors?: boolean;
  canImportSkills?: boolean;
  channelDeviceId?: string;
};
export type Agent = {
  id: string;
  name: string;
  enabled?: boolean;
  modelId: string;
  ownerUserId?: string;
  scope: string;
  revision: number;
  systemPrompt?: string;
  persona?: {
    icon?: string;
    color?: string;
    style: string;
    tone: string;
    verbosity: string;
    temperature: number;
  };
  skillAttachments?: { skillId: string; mode: string | number; context?: string }[];
  session?: { maxHistoryRuns?: number; summariesEnabled?: boolean; memoryFactExtractionEnabled?: boolean };
  runtime?: {
    reasoning?: string | null;
    maxRunDurationSeconds?: number | null;
    hitlExpirySeconds?: number | null;
    allowMultipleToolCalls?: boolean | null;
    allowConcurrentInvocation?: boolean | null;
    maxParallelTools?: number | null;
  };
  sandbox?: { enabled: boolean };
  toolExposure?: { exposedAsTool: boolean; description?: string; invocationTimeoutSeconds?: number };
  approvalConfig?: {
    agentToolIds?: string[];
    approvalRequiredAgentToolIds?: string[];
    requireMcpIds?: string[];
    requireMcpFunctionFilters?: Record<string, string[]>;
    disabledMcpFunctions?: Record<string, string[]>;
  };
  builtInTools?: { group: string; name: string; label: string; description: string }[];
  mcpBindings?: { connectorId: string; context: string }[];
};
export type Device = {
  id: string;
  userId: string;
  label: string;
  status: string;
  expiresAt?: string;
  code?: string;
};
export const sessionClient = createSessionClient({
  baseUrl: narad,
  requestJson: (path, body) => request(path, body),
});

export type DirectoryEntry = NaradSessionRecord & { kautukaMirrors?: string[] };

export function sessionFrom(record: DirectoryEntry, agents: Pick<Agent, 'id' | 'name'>[]): Session {
  return {
    id: record.id,
    destinations: Array.isArray(record.kautukaMirrors)
      ? record.kautukaMirrors.filter((value) => typeof value === 'string')
      : undefined,
    title: record.name || 'Untitled chat',
    agentId: record.agentId,
    agentName: agents.find((a) => a.id === record.agentId)?.name ?? record.agentId,
    updatedAt: record.updatedAt,
    resumable: record.resumable && !record.archived,
    activeRootRunId: record.activeRootRunId ?? undefined,
    status:
      record.availability !== 'available'
        ? 'Unavailable'
        : record.activeRootRunId
        ? 'In progress'
        : undefined,
  };
}

export async function directory(agents: Agent[]) {
  return (await collectSessions(sessionClient)).map((record) => sessionFrom(record, agents));
}

type Approval = {
  id: string;
  kind?: string;
  toolName: string;
  toolType: string;
  agentName?: string;
  argumentsJson?: string;
  expiresAt?: string;
  remainingChangeRequests?: number;
  actions?: { label: string; value: string }[];
};
type Access = {
  id: string;
  userId?: string;
  userDisplayName?: string;
  agentId?: string;
  agentDisplayName?: string;
  connectorId?: string;
  connectorDisplayName?: string;
  status: string;
  purpose?: string;
  destination: string;
  port: number;
  ownerCanApproveOwn?: boolean;
  waitingForAdmin?: boolean;
};
type AccessResponse = {
  requests: Access[];
  revision: number;
  privileges?: { canApproveOwn: boolean };
};

export async function inbox(me: Account): Promise<Decision[]> {
  const admin = me.role.toLowerCase() === 'admin';
  const [pending, network, { devices }] = await Promise.all([
    request<Approval[]>('/api/approvals/pending' + (admin ? '?scope=all' : '')),
    request<AccessResponse>('/api/network-access/requests'),
    request<{ devices: Device[] }>('/api/remote/devices'),
  ]);
  const decisions: Decision[] = pending.map((item) => ({
    id: item.id,
    title: item.toolName,
    detail: item.argumentsJson || item.toolType,
    agentName: item.agentName,
    kind: item.kind === 'workflow_review' || item.toolType === 'workflow_review' ? 'workflow' : 'approval',
    expiresAt: item.expiresAt,
    actions: (item.actions ?? [])
      .filter((action) => action.value !== 'request_changes' || !!item.remainingChangeRequests)
      .map((action) => ({
        id: action.value,
        label: action.label,
        reasonRequired: action.value === 'request_changes',
        confirm: action.value === 'approve' || action.value === 'stop_run' ? item.toolName : undefined,
      })),
  }));
  for (const item of network.requests) {
    if (item.status !== 'pending') continue;
    const canDecide =
      admin ||
      (!item.waitingForAdmin &&
        item.userId === me.id &&
        (item.ownerCanApproveOwn ?? network.privileges?.canApproveOwn));
    const scope =
      item.userId === 'system' ? 'system' : item.agentId ? 'agent' : item.connectorId ? 'connector' : 'user';
    const who =
      scope === 'system'
        ? 'Everyone'
        : [
            item.userDisplayName ?? item.userId,
            item.agentDisplayName ?? item.agentId,
            item.connectorDisplayName ?? item.connectorId,
          ]
            .filter(Boolean)
            .join(' · ');
    const title = item.destination + ':' + item.port;
    const detail = [
      who,
      item.purpose === 'probe'
        ? 'Only during this connection test.'
        : 'Saves a network rule for this ' + scope + '.',
    ]
      .filter(Boolean)
      .join('\n');
    decisions.push({
      id: item.id,
      title,
      detail,
      kind: 'network',
      network: { scope, revision: network.revision },
      actions: canDecide
        ? [
            {
              id: 'allow',
              label: 'Allow access',
              confirm: title + '\n' + detail,
            },
            {
              id: 'deny',
              label: 'Block access',
              confirm: title + '\n' + detail,
            },
          ]
        : [],
    });
  }
  for (const d of devices) {
    if (d.userId !== me.id || d.status !== 'pending' || !d.code) continue;
    decisions.push({
      id: d.id,
      kind: 'device',
      title: 'Connect ' + d.label + '?',
      expiresAt: d.expiresAt,
      code: d.code,
      detail: 'Only approve if your new phone shows ' + d.code + '.',
      actions: [
        {
          id: 'approve',
          label: 'Approve phone',
          confirm: 'Give ' + d.label + ' access to your account? Verify ' + d.code + ' on that phone.',
        },
        {
          id: 'deny',
          label: 'Cancel invitation',
          confirm: 'Cancel the connection request for ' + d.label + '?',
        },
      ],
    });
  }
  return decisions;
}
