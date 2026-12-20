export const executionContextOptions = [
  { value: 'OwnContext', label: 'Isolated' },
  { value: 'AgentContext', label: 'In agent sandbox' },
] as const;

export const skillFileAccessOptions = [
  { value: 'OwnContext', label: 'No access' },
  { value: 'OwnContextWithReadOnlyAgentFiles', label: 'Can read' },
  { value: 'OwnContextWithEditableAgentFiles', label: 'Can edit' },
] as const;
