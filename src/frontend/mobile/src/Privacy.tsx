import React, { useEffect, useState } from 'react';
import { Alert, NativeModules, PermissionsAndroid, Platform, Switch, Text, View } from 'react-native';
import { c, s } from './design';

export function Privacy() {
  const phone = NativeModules.Kautuka;
  const [busy, working] = useState(false);
  async function apply(change: () => Promise<void>) {
    working(true);
    try {
      await change();
    } catch {
      Alert.alert('Could not update phone settings');
    } finally {
      working(false);
    }
  }
  const [prefs, set] = useState<{ lock: boolean; alerts: boolean }>();
  async function refresh() {
    set(await phone.privacySettings());
  }
  useEffect(() => {
    if (phone?.privacySettings) void phone.privacySettings().then(set);
  }, [phone]);
  if (!prefs) return null;
  async function changeLock() {
    if (!(await phone.changeLock()))
      Alert.alert(
        'Lock unchanged',
        'Set up a screen lock in Android settings and verify your identity to change this option.',
      );
    await refresh();
  }
  async function toggle() {
    const enable = !prefs?.alerts;
    if (
      enable &&
      Number(Platform.Version) >= 33 &&
      (await PermissionsAndroid.request(PermissionsAndroid.PERMISSIONS.POST_NOTIFICATIONS)) !== 'granted'
    ) {
      Alert.alert('Notifications are off', 'Allow notifications for Kautuka in Android settings.');
      return;
    }
    phone.alerts(enable);
    await refresh();
  }
  return (
    <View style={s.card}>
      <Text style={s.heading}>This phone</Text>
      <View style={s.row}>
        <View style={s.fill}>
          <Text style={s.strong}>App lock</Text>
          <Text style={s.small}>Use biometrics or your screen lock when you return.</Text>
        </View>
        <Switch
          accessibilityLabel="App lock"
          trackColor={{ true: c.blue }}
          thumbColor={c.white}
          disabled={busy}
          value={prefs.lock}
          onValueChange={() => apply(changeLock)}
        />
      </View>
      <View style={s.row}>
        <View style={s.fill}>
          <Text style={s.strong}>Notifications</Text>
          <Text style={s.small}>
            Replies, approvals and connection alerts while running in the background.
          </Text>
        </View>
        <Switch
          accessibilityLabel="Notifications"
          trackColor={{ true: c.blue }}
          thumbColor={c.white}
          disabled={busy}
          value={prefs.alerts}
          onValueChange={() => apply(toggle)}
        />
      </View>
    </View>
  );
}
