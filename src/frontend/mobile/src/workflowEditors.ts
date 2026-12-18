import type { SettingField } from './client';
import { InputError, type Editor } from './editors';
import { enc, request, type Account, type Agent } from './gateway';

const workflows = '/api/workflows';
const schedules = '/api/autopilot/schedules';
const group = 'Workflows';
type Definition = {
  id: string;
  name: string;
  ownerUserId: string;
  revision: number;
  archived?: boolean;
  governed: boolean;
  nodes: {
    agentId: string;
    requiresReview: boolean;
    sideEffects: string;
    memoryWrites: boolean;
    outputKind: string;
  }[];
  inputSchema: {
    type: string;
    properties?: Record<string, { type: string; title?: string }>;
    required?: string[];
  };
};
type Run = {
  workflowId: string;
  ownerUserId: string;
  status: string;
  currentNodeId?: string;
  createdAt: string;
};
type Schedule = {
  targetId: string;
  ownerUserId: string;
  targetType: string;
  isPaused: boolean;
  mode: string;
  nextDueAt?: string;
  timeZoneId: string;
};

// These POSTs have no idempotency contract. A lost acknowledgement requires a fresh list.
function once(save: Editor['save']): Editor['save'] {
  let pending = false;
  return async (action, fields) => {
    if (pending) throw new InputError('Refresh and check the workflow before trying again.');
    pending = true;
    try {
      await save(action, fields);
    } catch (error) {
      if (error instanceof InputError) pending = false;
      throw error;
    }
  };
}

function createEditor(agents: Agent[]): Editor {
  return {
    item: {
      id: 'workflow:create',
      group,
      title: 'Create a workflow',
      detail: 'Give one helper a repeatable task. You review the result each time.',
      fields: [
        { id: 'name', label: 'Workflow name', required: true },
        {
          id: 'agent',
          label: 'Helper',
          required: true,
          choices: agents.map(({ id, name }) => ({ id, label: name })),
        },
        { id: 'task', label: 'Instructions', required: true, placeholder: 'Prepare a daily project summary' },
      ],
      options: [
        { id: 'create', label: 'Create workflow', confirm: 'Save these instructions without running them?' },
      ],
    },
    save: once(async (action, values) => {
      const name = values.name?.trim();
      const promptTemplate = values.task?.trim();
      if (action !== 'create' || !name || !promptTemplate || !agents.some((a) => a.id === values.agent))
        throw new InputError('Enter a name, choose a helper and add instructions.');
      if (promptTemplate.includes('{{'))
        throw new InputError('Use plain instructions without template fields.');
      const workingSchema = { type: 'object', properties: { result: { type: 'string' } } };
      await request(workflows, {
        name,
        governed: true,
        inputSchema: { type: 'object', properties: {} },
        workingSchema,
        outputSchema: workingSchema,
        nodes: [
          {
            nodeId: 'prepare',
            agentId: values.agent,
            promptTemplate,
            outputKind: 'schema',
            outputSchema: { ...workingSchema, required: ['result'] },
            maps: [{ from: '/result', to: '/result' }],
            sideEffects: 'none',
            memoryWrites: false,
            requiresReview: true,
            maxRetries: 0,
          },
        ],
      });
    }),
  };
}

function inputs(workflow: Definition): SettingField[] | undefined {
  const schema = workflow.inputSchema;
  if (schema.type !== 'object') return;
  const properties = Object.entries(schema.properties ?? {});
  if (properties.length > 12 || properties.some(([, property]) => property.type !== 'string')) return;
  return properties.map(([key, property]) => ({
    id: 'input:' + key,
    label: property.title || key,
    required: schema.required?.includes(key),
  }));
}

function runEditor(workflow: Definition, detail: string, canSchedule: boolean, agents: Agent[]): Editor {
  const fields = inputs(workflow);
  const ready =
    fields &&
    workflow.governed &&
    workflow.nodes.length > 0 &&
    workflow.nodes.every(
      (step) =>
        step.requiresReview &&
        step.memoryWrites === false &&
        step.sideEffects === 'none' &&
        step.outputKind === 'schema' &&
        agents.some((agent) => agent.id === step.agentId),
    );
  const options: Editor['item']['options'] = [];
  if (ready) {
    options.push({
      id: 'run',
      label: 'Run now',
      confirm: 'Start ' + workflow.name + ' now? Each step needs review.',
    });
    if (canSchedule) {
      fields.push(
        {
          id: 'frequency',
          label: 'Repeat',
          value: 'daily',
          choices: [
            { id: 'daily', label: 'Every day' },
            { id: 'weekdays', label: 'Weekdays' },
          ],
        },
        { id: 'time', label: 'Schedule time in your Kautuka time zone (24-hour)', value: '09:00' },
      );
      options.push({
        id: 'schedule',
        label: 'Add schedule',
        confirm:
          'Repeat ' +
          workflow.name +
          ' at the selected time? You must approve each run in your inbox. Manage the schedule on your computer.',
      });
    }
  }
  return {
    item: {
      id: 'workflow:' + workflow.id,
      group,
      title: workflow.name,
      detail: ready ? detail : detail + '\nUse your computer to run this workflow.',
      fields: ready ? fields : [],
      options,
    },
    save: once(async (action, values) => {
      if (!ready || !options.some((option) => option.id === action))
        throw new InputError('Refresh to check available workflow actions.');
      const input = Object.fromEntries(
        fields
          .filter((field) => field.id.startsWith('input:'))
          .flatMap((field) => {
            const value = values[field.id]?.trim();
            if (field.required && !value) throw new InputError('Enter ' + field.label + '.');
            return value ? [[field.id.slice(6), value]] : [];
          }),
      );
      const path = workflows + '/' + enc(workflow.id);
      const latest = await request<Definition>(path);
      const expectedRevision = workflow.revision;
      if (
        latest.id !== workflow.id ||
        latest.ownerUserId !== workflow.ownerUserId ||
        latest.archived ||
        latest.revision !== expectedRevision
      )
        throw new InputError('This workflow changed. Refresh and review it again.');
      if (action === 'run') {
        await request(path + '/instances', { input, expectedRevision, files: [] });
        return;
      }
      const time = values.time?.trim();
      const frequency = values.frequency;
      if (
        !time ||
        !/^([01]\d|2[0-3]):[0-5]\d$/.test(time) ||
        !['daily', 'weekdays'].includes(frequency ?? '')
      )
        throw new InputError('Choose a repeat option and enter a time such as 09:30.');
      const [hour, minute] = time.split(':').map(Number);
      await request(schedules, {
        targetType: 'workflow',
        targetId: workflow.id,
        expectedRevision,
        cronExpression: minute + ' ' + hour + ' * * ' + (frequency === 'daily' ? '*' : '1-5'),
        mode: 'needs_approval',
        schedulePromptContext: JSON.stringify(input),
        workspaceFilePaths: [],
        notifyUiInbox: true,
        notifyChannels: false,
        preRunApprovalExpiryPolicy: 'next_occurrence',
        overlapPolicy: 'skip_and_notify',
      });
    }),
  };
}

export async function workflowEditors(me: Account, agents: Agent[]): Promise<Editor[]> {
  const [definitions, runs, plans] = await Promise.all([
    request<Definition[]>(workflows),
    request<Run[]>(workflows + '/instances?limit=50'),
    request<Schedule[]>(schedules),
  ]);
  const enabled = agents.filter((agent) => agent.enabled !== false);
  const editors = enabled.length ? [createEditor(enabled)] : [];
  for (const workflow of definitions) {
    if (workflow.ownerUserId !== me.id || workflow.archived) continue;
    const recent = runs
      .filter((run) => run.ownerUserId === me.id && run.workflowId === workflow.id)
      .sort((a, b) => Date.parse(b.createdAt) - Date.parse(a.createdAt))[0];
    const existing = plans.filter(
      (p) => p.ownerUserId === me.id && p.targetType === 'workflow' && p.targetId === workflow.id,
    );
    const detail = [
      workflow.nodes
        .map((step) => agents.find((a) => a.id === step.agentId)?.name ?? 'Unavailable helper')
        .join(' → '),
      recent
        ? 'Latest run · ' +
          recent.status.replace(/_/g, ' ') +
          (recent.currentNodeId ? ' · ' + recent.currentNodeId : '')
        : 'No recent runs',
      ...existing.map((p) =>
        p.isPaused || p.mode === 'off'
          ? 'Schedule paused'
          : p.nextDueAt
          ? 'Next · ' + new Date(p.nextDueAt).toLocaleString() + ' (phone time)'
          : 'Scheduled · ' + p.timeZoneId,
      ),
    ].join('\n');
    editors.push(runEditor(workflow, detail, existing.length === 0, enabled));
  }
  return editors;
}
