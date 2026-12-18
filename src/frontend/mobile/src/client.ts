export type Session = {
  id: string;
  title: string;
  agentId: string;
  agentName: string;
  status?: string;
  updatedAt?: string;
  destinations?: string[];
  activeRootRunId?: string;
};

export type Message = {
  id: string;
  role: 'user' | 'assistant' | 'system';
  text: string;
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
  section?: 'Connectors' | 'Main' | 'Persona' | 'Runtime';
  id: string;
  label: string;
  type?: 'text' | 'secret' | 'number' | 'url';
  required?: boolean;
  placeholder?: string;
  value?: string;
  choices?: { id: string; label: string }[];
};

export type Setting = {
  group?: string;
  connectorInfo?: string;
  agent?: {
    id: string;
    revision: number;
    skills: string[];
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
  messages: { id: string; content: string }[];
  throughOrder: number;
  maintenanceMessage?: string;
};
export type Entry = { sequence: number; type: string; time: string; run?: string; label?: string };

export type Snapshot = {
  status: 'unpaired' | 'pairing' | 'confirm' | 'connecting' | 'online' | 'offline' | 'revoked';
  notice?: string;
  pairingCode?: string;
  installation?: string;
  user?: string;
  agents: { id: string; name: string }[];
  sessions: Session[];
  activeSessionId?: string;
  messages: Message[];
  entries?: Entry[];
  queue?: Queue;
  queueError?: boolean;
  attachments?: { id: string; name: string }[];
  queuedFiles?: { id: string; name: string }[];
  decisions: Decision[];
  inboxAvailable?: boolean;
  settings: Setting[];
};

export interface MobileClient {
  getSnapshot(): Snapshot;
  subscribe(onChange: () => void): () => void;
  refresh(): Promise<void>;
  pair(invitation: string): Promise<void>;
  confirm(): Promise<void>;
  disconnect(): Promise<void>;
  open(session: Session): Promise<void>;
  create(agentId: string): Promise<void>;
  send(text: string): Promise<void>;
  decide(decision: Decision, actionId: string, reason?: string): Promise<void>;
  configure(setting: Setting, optionId: string, values?: Record<string, string>): Promise<void>;
  attach?(): Promise<void>;
  removeFile?(id: string): void;
  removeQueued?(target: { messageId: string } | { throughOrder: number }): Promise<void>;
  stopRun?(): Promise<void>;
  download?(id: string): Promise<void>;
}
