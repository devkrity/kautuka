export type AgentIdentity = { icon?: string; color?: string };

export function agentIdentity(persona?: AgentIdentity): Required<AgentIdentity> {
  const icon = persona?.icon?.trim();
  const color = persona?.color;
  return {
    icon: icon && icon.length <= 16 && !/[\r\n]/.test(icon) ? icon : '🤖',
    color: color && /^#[0-9a-f]{6}$/i.test(color) ? color : '#0F766E',
  };
}

export type Session = {
  id: string;
  title: string;
  agentId: string;
  agentName: string;
  status?: string;
  updatedAt?: string;
  destinations?: string[];
  resumable?: boolean;
  activeRootRunId?: string;
};

export type Action = { id: string; label: string; time?: string; status: string };
export type Message = {
  time?: string;
  root?: string;
  actions?: Action[];
  stage?: string;
  failure?: string;
  usage?: { promptTokens?: number; completionTokens?: number; totalTokens?: number; elapsedMs?: number };
  id: string;
  role: 'user' | 'assistant' | 'system';
  text: string;
  reasoning?: string;
  reasoningLive?: boolean;
  pending?: boolean;
};

export type Decision = {
  id: string;
  title: string;
  detail: string;
  kind: 'approval' | 'network' | 'workflow' | 'device';
  code?: string;
  network?: {
    scope: 'agent' | 'connector' | 'system' | 'user';
    revision: number;
  };
  agentName?: string;
  expiresAt?: string;
  actions: {
    id: string;
    label: string;
    confirm?: string;
    reasonRequired?: boolean;
  }[];
};

export type SettingField = {
  reasoning?: { providerId?: string; models?: Record<string, string> };
  agentTool?: AgentIdentity & { id: string; revision: number; description?: string; unavailable: boolean };
  section?: 'Connectors' | 'Main' | 'Persona' | 'Runtime' | 'Skills';
  skill?: { name: string; description: string; available: boolean };
  connector?: string;
  legacyFileAccess?: boolean;
  id: string;
  label: string;
  type?: 'text' | 'secret' | 'number' | 'url';
  required?: boolean;
  placeholder?: string;
  value?: string;
  choices?: { id: string; label: string }[];
};

export type Revision = { revision: number; createdAt: string; changedSettingNames: string[] };
export type RevisionChange = { settingName: string; before: unknown; after: unknown };
export type Setting = {
  group?: string;
  connectorInfo?: string;
  agent?: AgentIdentity & {
    id: string;
    revision: number;
    skills: string[];
    catalogAvailable?: boolean;
    sandbox?: boolean;
    channels?: { telegram: boolean; separate: boolean; slack: boolean };
    connectors: string[];
    persona: boolean;
  };
  fields?: SettingField[];
  id: string;
  title: string;
  detail: string;
  options: { id: string; label: string; confirm?: string }[];
};

export type Queue = {
  messages: { id: string; content: string; order?: number }[];
  throughOrder: number;
  maintenanceMessage?: string;
};
export type Snapshot = {
  status: 'unpaired' | 'pairing' | 'confirm' | 'connecting' | 'online' | 'offline' | 'revoked';
  notice?: string;
  pairingCode?: string;
  installation?: string;
  user?: string;
  agents: (AgentIdentity & { id: string; name: string })[];
  sessions: Session[];
  activeSessionId?: string;
  messages: Message[];
  hasOlder?: boolean;
  outgoing?: Message[];
  queue?: Queue;
  queueError?: boolean;
  attachments?: { id: string; name: string }[];
  queuedFiles?: { id: string; name: string }[];
  decisions: Decision[];
  inboxAvailable?: boolean;
  settings: Setting[];
  admin?: boolean;
};

export interface MobileClient {
  getSnapshot(): Snapshot;
  subscribe(onChange: () => void): () => void;
  refresh(): Promise<void>;
  pair(invitation: string): Promise<void>;
  confirm(): Promise<void>;
  disconnect(): Promise<void>;
  open(session: Session): Promise<void>;
  loadOlder?(): Promise<void>;
  create(agentId: string): Promise<void>;
  send(text: string): Promise<void>;
  decide(decision: Decision, actionId: string, reason?: string): Promise<void>;
  revisions(setting: Setting): Promise<Revision[]>;
  changes(setting: Setting, revision: number): Promise<RevisionChange[]>;
  openGroup?(name: string, selected: string): Promise<Setting[]>;
  closeGroup?(): void;
  configure(setting: Setting, optionId: string, values?: Record<string, string>): Promise<void>;
  attach?(): Promise<void>;
  removeFile?(id: string): void;
  removeQueued?(target: { messageId: string } | { throughOrder: number }): Promise<void>;
  stopRun?(): Promise<void>;
  download?(id: string): Promise<void>;
}
