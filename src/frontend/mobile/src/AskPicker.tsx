import React, { useState } from 'react';
import { Text, TextInput, View } from 'react-native';
import type { Session, Snapshot } from './client';
import { AgentAvatar, ChatRow } from './ChatRow';
import { Icon, Row, useDesign } from './design';

export type AskRequest = { text: string; pairing: string; agent?: string; session?: string };

export function AskPicker({
  request,
  agents,
  sessions,
  drafts,
  disabled,
  selected,
  select,
  choose,
}: {
  request: AskRequest;
  agents: Snapshot['agents'];
  sessions: Session[];
  drafts: Record<string, string>;
  disabled: boolean;
  selected: string;
  select: (id: string) => void;
  choose: (agentId: string, session?: Session) => void;
}) {
  const { s, c } = useDesign();
  const [search, setSearch] = useState('');
  const agent = agents.find((a) => a.id === selected);
  const available = sessions.filter((item) => item.resumable !== false && item.status !== 'Unavailable');
  const recent = available.find((item) => item.id === request.session && item.agentId === request.agent);
  const previous = agents.find((a) => a.id === recent?.agentId);
  const chats = available.filter((item) => item.agentId === selected);
  const results = chats.filter((item) => item.title.toLowerCase().includes(search.trim().toLowerCase()));
  return (
    <>
      {!agent && previous && recent && (
        <View style={s.card}>
          <Text style={s.small}>Last used</Text>
          <Row
            leading={<AgentAvatar agent={previous} />}
            title={previous.name + ' · ' + recent.title}
            detail={[recent.destinations?.join(' · '), drafts[recent.id] ? 'Draft' : null]
              .filter(Boolean)
              .join(' · ')}
            disabled={disabled}
            onPress={() => choose(previous.id, recent)}
          />
        </View>
      )}
      {agent ? (
        <>
          <Row
            leading={<AgentAvatar agent={agent} />}
            title={agent.name}
            detail="Change agent"
            onPress={() => select('')}
            disabled={disabled}
          />
          <Row
            leading={<Icon name="compose" />}
            title="New chat"
            disabled={disabled}
            onPress={() => choose(agent.id)}
          />
          {!!chats.length && (
            <View>
              <Text style={s.strong}>Conversations</Text>
              {chats.length > 5 && (
                <TextInput
                  style={[s.body, s.input]}
                  placeholder="Search conversations"
                  accessibilityLabel="Search conversations"
                  placeholderTextColor={c.muted}
                  value={search}
                  onChangeText={setSearch}
                />
              )}
              {!results.length && <Text style={s.small}>No matching conversations.</Text>}
              {results.map((item) => (
                <ChatRow
                  key={item.id}
                  grouped
                  session={item}
                  draft={drafts[item.id]}
                  disabled={disabled}
                  onPress={() => choose(agent.id, item)}
                />
              ))}
            </View>
          )}
        </>
      ) : (
        <View>
          <Text style={s.strong}>Choose an agent</Text>
          {!agents.length && <Text style={s.small}>No agents available.</Text>}
          {agents.map((a) => (
            <Row
              key={a.id}
              leading={<AgentAvatar agent={a} />}
              title={a.name}
              disabled={disabled}
              onPress={() => select(a.id)}
            />
          ))}
        </View>
      )}
      {!!request.text && (
        <View style={s.card}>
          <Text style={s.small}>Shared text · Review before sending</Text>
          <Text style={s.body} numberOfLines={3}>
            {request.text}
          </Text>
        </View>
      )}
    </>
  );
}
