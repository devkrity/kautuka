import React, { useState, useEffect } from 'react';
import { ActivityIndicator, NativeModules, Pressable, Text, TextInput, View } from 'react-native';
import { Preference } from './Actions';
import type { Operations } from './Pairing';
import type { Setting } from './client';
import { Icon, useDesign, Button } from './design';

export function MoreGroup({ name, refresh, ...ops }: Operations & { name: string; refresh: number }) {
  const { client, snapshot } = ops;
  const { s, c } = useDesign();
  const [source, select] = useState('');
  const [items, set] = useState<Setting[] | null>();
  const [filter, search] = useState('');
  const [limit, more] = useState(10);
  const [revision, reload] = useState(0);
  const [message, notify] = useState('');
  const online = snapshot.status === 'online';
  useEffect(() => {
    let live = true;
    set(undefined);
    if (online && client.openGroup)
      client.openGroup(name, source).then(
        (rows) => {
          if (live) set(rows);
        },
        () => {
          if (live) set(null);
        },
      );
    return () => {
      live = false;
      client.closeGroup?.();
    };
  }, [name, client, source, revision, refresh, online]);
  const sources = [{ name: 'Personal memories', id: '' }, ...snapshot.agents];
  const matches = items?.filter((item) =>
    (item.title + ' ' + item.detail).toLowerCase().includes(filter.trim().toLowerCase()),
  );
  return (
    <View style={s.gap}>
      {name === 'Memory' && (
        <Pressable
          accessibilityLabel="Memory source"
          accessibilityRole="button"
          style={[s.row, s.item]}
          onPress={async () => {
            const i = await NativeModules.Kautuka.choose(
              'Memory source',
              sources.map((x) => x.name),
              sources.findIndex((x) => x.id === source),
            );
            if (typeof i === 'number' && sources[i]) {
              select(sources[i]!.id);
              search('');
              more(10);
              notify('');
            }
          }}
        >
          <Text style={[s.strong, s.fill]}>
            {sources.find((x) => x.id === source)?.name ?? 'Choose source'}
          </Text>
          <Icon name="down" />
        </Pressable>
      )}
      {name === 'Skills' && <Text style={s.small}>Manage each agent’s access in Agents → Skills.</Text>}
      {name === 'Members' && (
        <Text style={s.small}>
          Choose who can install skills and connectors. Administrators can install both.
        </Text>
      )}
      {!!message && (
        <Text accessibilityLiveRegion="polite" style={s.small}>
          {message}
        </Text>
      )}
      {!online ? (
        <Text style={s.body}>Reconnect to load {name}.</Text>
      ) : items === undefined ? (
        <ActivityIndicator accessibilityLabel={'Loading ' + name} color={c.blue} />
      ) : items === null ? (
        <>
          <Text style={s.body}>Could not load {name}. Check your connection and Gateway version.</Text>
          <Button tone="secondary" label="Try again" onPress={() => reload((n) => n + 1)} />
        </>
      ) : (
        <>
          {(items.length > 5 || !!filter) && (
            <TextInput
              placeholder={'Search ' + name.toLowerCase()}
              accessibilityLabel={'Search ' + name}
              value={filter}
              style={s.input}
              placeholderTextColor={c.muted}
              onChangeText={(v) => {
                search(v);
                more(10);
              }}
            />
          )}
          {!matches?.length && <Text style={s.small}>{filter ? 'No matches.' : 'Nothing here yet.'}</Text>}
          {matches?.slice(0, limit).map((item) => (
            <Preference
              {...ops}
              key={item.id}
              item={item}
              afterSave={(action) => {
                notify(
                  ((
                    {
                      test: 'Test requested',
                      suspend: 'Suspended',
                      recover: 'Recovery started',
                      pair: 'Pairing requested',
                      run: 'Run requested',
                      schedule: 'Schedule added',
                      create: 'Workflow created',
                      import: 'Skill installed',
                      remove: 'Deleted',
                      copy: 'Personal copy saved',
                    } as Record<string, string>
                  )[action] ?? 'Saved') +
                    ' · ' +
                    item.title,
                );
                reload((n) => n + 1);
              }}
            />
          ))}
          {!!matches && matches.length > limit && (
            <Button label="Show more" tone="secondary" onPress={() => more((n) => n + 10)} />
          )}
        </>
      )}
    </View>
  );
}
