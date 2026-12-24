import { InputError, type Editor } from './editors';
import { ApiError, native, directory, enc, request, type Account, type Agent } from './gateway';
import type { Session } from './client';

type Fact = {
  id: string;
  title: string;
  content: string;
  category: string;
  updatedAt: string;
};

type Bundle = {
  facts: Fact[];
  sessions?: {
    id: string;
    targetType: string;
    targetId: string;
    originator?: string;
    archivedAt?: string | null;
  }[];
  sharedSessionIds?: string[] | null;
};

type Preferences = { usePersonal: boolean; share: boolean; consume: boolean };

const group = 'Memory';
const personal = '/api/memories/personal';

function information(id: string, title: string, detail: string): Editor {
  return {
    item: { id, group, title, detail, options: [] },
    save: async () => {
      throw new InputError('Read only.');
    },
  };
}

async function versioned(action: () => Promise<unknown>, conflict: string) {
  try {
    await action();
  } catch (error) {
    if (error instanceof ApiError && (error.status === 409 || error.status === 404))
      throw new InputError(conflict);
    throw error;
  }
}

function personalEditor(fact: Fact): Editor {
  const path = personal + '/' + enc(fact.id);
  const caption = fact.title || 'Personal memory';
  return {
    item: {
      id: 'personal:' + fact.id,
      group,
      title: caption,
      detail: 'Personal · ' + fact.content,
      fields: [
        { id: 'title', label: 'Title', value: fact.title },
        { id: 'content', label: 'Content', value: fact.content, required: true },
        { id: 'category', label: 'Category', value: fact.category },
      ],
      options: [
        {
          id: 'save',
          label: 'Save personal memory',
          confirm: 'Update this copy for helpers allowed to use your personal memories?',
        },
        {
          id: 'remove',
          label: 'Delete personal memory',
          confirm: 'Delete this personal copy? Other notes and earlier replies will remain.',
        },
      ],
    },
    save: async (option, fields) => {
      if (option === 'remove') {
        const latest = await request<Fact[]>(personal);
        if (
          !fact.updatedAt ||
          !latest.some((note) => note.id === fact.id && note.updatedAt === fact.updatedAt)
        )
          throw new InputError('This memory changed. Refresh before deleting.');
        await request(path, undefined, 'DELETE');
        return;
      }
      const content = fields.content?.trim();
      if (option !== 'save' || !content || !fact.updatedAt) throw new InputError('Enter the memory content.');
      const title = (fields.title ?? fact.title).trim();
      await versioned(
        () =>
          request(
            path,
            {
              title: title === fact.content && fact.title === fact.content ? content : title,
              content,
              category: (fields.category ?? fact.category).trim() || 'general',
              updatedAt: fact.updatedAt,
            },
            'PUT',
          ),
        'This personal memory changed. Refresh and review the latest copy.',
      );
    },
  };
}

function helperEditor(agent: Agent, base: string, fact: Fact): Editor {
  return {
    item: {
      id: JSON.stringify(['memory', agent.id, fact.id]),
      group,
      title: agent.name + ' · ' + (fact.title || 'Helper note'),
      detail: fact.content,
      options: [
        {
          id: 'copy',
          label: 'Save a personal copy',
          confirm:
            'Keep a separate copy for helpers allowed to use your personal memories? The original note and sharing settings will stay as they are.',
        },
      ],
    },
    save: async (option) => {
      if (option !== 'copy' || !fact.updatedAt) throw new InputError('Refresh to review this note.');
      await versioned(
        () =>
          request(
            base + '/facts/' + enc(fact.id) + '/personal?updatedAt=' + enc(fact.updatedAt),
            undefined,
            'POST',
          ),
        'This note changed or was already copied. Refresh to review your memories.',
      );
    },
  };
}

function historyEditor(session: Session, shared: boolean): Editor {
  const id = shared ? 'revoke' : 'share';
  return {
    item: {
      id: 'history:' + session.id,
      group,
      title: session.agentName + ' · ' + session.title,
      detail: shared ? 'Chat shared with allowed helpers' : 'Chat kept private from other helpers',
      options: [
        {
          id,
          label: shared ? 'Stop sharing this chat' : 'Share this chat',
          confirm: shared
            ? 'Stop sharing “' +
              session.title +
              '” with other helpers? Earlier replies and personal copies will remain.'
            : 'Allow other permitted helpers to use your past and future messages in “' +
              session.title +
              '”, even when note sharing is off?',
        },
      ],
    },
    save: async (option) => {
      if (option !== id) throw new InputError('Refresh before changing chat sharing.');
      await request(
        '/api/sessions/' + enc(session.id) + '/history-sharing?shared=' + String(!shared),
        undefined,
        'PUT',
      );
    },
  };
}

async function helperMemories(agent: Agent, sessions: Session[]): Promise<Editor[]> {
  const base = '/api/memories/agents/' + enc(agent.id);
  const [bundle, preferences] = await Promise.all([
    request<Bundle>(base),
    request<Preferences>(base + '/preferences'),
  ]);
  const choice = (enabled: boolean) => (enabled ? 'On' : 'Off');
  const result: Editor[] = [
    information(
      'preferences:' + agent.id,
      agent.name + ' · Memory permissions',
      'Use personal notes · ' +
        choice(preferences.usePersonal) +
        '\nShare helper notes · ' +
        choice(preferences.share) +
        '\nUse shared notes and chats · ' +
        choice(preferences.consume),
    ),
  ];
  const keys = ['usePersonal', 'share', 'consume'] as const;
  if (keys.every((k) => typeof preferences[k] === 'boolean')) {
    const version = keys.map((k) => (preferences[k] ? '1' : '0')).join('');
    const entry = result[0]!;
    entry.item.fields = keys.map((id, i) => ({
      id,
      label: ['Use my personal memories', 'Share this agent’s notes', 'Use shared notes and chats'][i]!,
      value: preferences[id] ? 'yes' : 'no',
      choices: [
        { id: 'no', label: 'Off' },
        { id: 'yes', label: 'On' },
      ],
    }));
    entry.item.options = [
      {
        id: 'save',
        label: 'Save memory permissions',
        confirm:
          'Update memory access for ' +
          agent.name +
          '? Sharing makes notes available to other permitted agents on your account.',
      },
    ];
    entry.save = async (option, fields) => {
      if (option !== 'save' || keys.some((k) => !['yes', 'no'].includes(fields[k] ?? '')))
        throw new InputError('Check all three memory permissions.');
      const body = Object.fromEntries(keys.map((k) => [k, fields[k] === 'yes']));
      const status = await native.saveMemoryPreferences(base + '/preferences', version, JSON.stringify(body));
      if (status === 412) throw new InputError('Memory permissions changed. Refresh before saving.');
      if (status !== 204) throw new ApiError(status);
    };
  }
  for (const fact of bundle.facts) result.push(helperEditor(agent, base, fact));
  // Narad discovers chats. Gateway memory metadata identifies which can be shared.
  const eligible = new Set(
    (bundle.sessions ?? [])
      .filter(
        (session) =>
          session.targetType === 'agent' &&
          session.targetId === agent.id &&
          session.originator === 'chat' &&
          !session.archivedAt,
      )
      .map((session) => session.id),
  );
  const shared = new Set(bundle.sharedSessionIds ?? []);
  for (const session of sessions) {
    if (session.agentId === agent.id && eligible.has(session.id))
      result.push(historyEditor(session, shared.has(session.id)));
  }
  return result;
}

export async function memoryEditors(me: Account, agents: Agent[], selected?: string): Promise<Editor[]> {
  const helpers =
    selected === undefined ? agents : agents.filter((agent) => !!selected && agent.id === selected);
  const [copies, sessions] = await Promise.all([
    selected
      ? Promise.resolve([])
      : request<(Fact & { targetType: string; ownerUserId?: string })[]>(personal),
    helpers.length ? directory(helpers) : Promise.resolve([]),
  ]);
  const result = copies
    .filter(
      (fact) => fact.targetType === 'user' && (fact.ownerUserId === undefined || fact.ownerUserId === me.id),
    )
    .map(personalEditor);
  if (!selected && !result.length)
    result.push(
      information(
        'personal-empty',
        'Personal memories',
        'Save a personal copy from a helper note to keep it here.',
      ),
    );
  // A bundle can also contain messages. Process one helper at a time and retain only notes and sharing choices.
  for (const agent of helpers) {
    try {
      result.push(...(await helperMemories(agent, sessions)));
    } catch (error) {
      if (!(error instanceof ApiError) || error.status === 401) throw error;
      result.push(
        information('unavailable:' + agent.id, agent.name, 'Memory unavailable. Refresh to try again.'),
      );
    }
  }
  return result;
}
