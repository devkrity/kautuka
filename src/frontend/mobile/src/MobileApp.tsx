import React, { useCallback, useEffect, useRef, useState, useSyncExternalStore } from 'react';
import {
  ActivityIndicator,
  KeyboardAvoidingView,
  AppState,
  StatusBar,
  useColorScheme,
  StyleSheet,
  Text,
  View,
} from 'react-native';
import { SafeAreaView } from 'react-native-safe-area-context';
import type { MobileClient } from './client';
import { Brand, useDesign, themed } from './design';
import { Pairing } from './Pairing';
import { Workspace } from './Workspace';

export function MobileApp({ client }: { client: MobileClient }) {
  const { c, s } = useDesign();
  const styles = useStyles();
  const scheme = useColorScheme();
  const subscribe = useCallback((notify: () => void) => client.subscribe(notify), [client]);
  const snapshot = useSyncExternalStore(subscribe, () => client.getSnapshot());
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(false);
  const executing = useRef(false);

  const run = useCallback(async (work: () => Promise<void>) => {
    if (executing.current) return;
    executing.current = true;
    setBusy(true);
    setError(false);
    try {
      await work();
    } catch {
      // Native exceptions can contain private network details. Show only user-safe adapter notices.
      setError(true);
    } finally {
      executing.current = false;
      setBusy(false);
    }
  }, []);

  useEffect(() => {
    void run(() => client.refresh());
    const subscription = AppState.addEventListener('change', (state) => {
      if (state === 'active' && ['offline', 'connecting'].includes(client.getSnapshot().status)) {
        void run(() => client.refresh());
      }
    });
    return () => subscription.remove();
  }, [client, run]);

  const { status, notice, installation, user } = snapshot;
  const pairing = ['unpaired', 'pairing', 'revoked', 'confirm'].includes(status);
  const restoring = status === 'connecting' && !installation && !user;
  const operations = { client, snapshot, busy, run };
  return (
    <KeyboardAvoidingView style={s.fill} behavior="padding">
      <SafeAreaView style={s.root}>
        <StatusBar barStyle={scheme === 'dark' ? 'light-content' : 'dark-content'} />
        <View style={s.canvas}>
          {(notice || error) && (
            <Text accessibilityRole="alert" accessibilityLiveRegion="assertive" style={styles.notice}>
              {notice || 'Couldn’t finish that action. Check the connection and refresh before trying again.'}
            </Text>
          )}
          {busy && !restoring && (
            <ActivityIndicator color={c.blue} style={styles.progress} accessibilityLabel="Working" />
          )}
          {restoring ? (
            <View style={[s.fill, styles.reconnecting]}>
              <Brand />
              <ActivityIndicator color={c.blue} />
              <Text accessibilityLiveRegion="polite" style={s.body}>
                Reconnecting…
              </Text>
            </View>
          ) : pairing ? (
            <Pairing {...operations} />
          ) : (
            <Workspace {...operations} key={JSON.stringify([installation, user])} />
          )}
        </View>
      </SafeAreaView>
    </KeyboardAvoidingView>
  );
}

const useStyles = themed((c) =>
  StyleSheet.create({
    reconnecting: { justifyContent: 'center', alignItems: 'center', gap: 18 },
    notice: {
      color: c.ink,
      backgroundColor: c.notice,
      paddingHorizontal: 20,
      paddingVertical: 12,
      fontSize: 15,
      lineHeight: 22,
    },
    progress: { position: 'absolute', top: 6, alignSelf: 'center', zIndex: 2 },
  }),
);
