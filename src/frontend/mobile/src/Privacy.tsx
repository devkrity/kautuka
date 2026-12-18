import React, { useEffect, useState } from 'react';
import {
  Alert,
  Pressable,
  NativeModules,
  PermissionsAndroid,
  Platform,
  Switch,
  Text,
  View,
} from 'react-native';
import { Icon, useDesign } from './design';

export function Privacy() {
  const { c, s } = useDesign();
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
  const [prefs, set] = useState<{
    lock: boolean;
    alerts: boolean;
    connectionAlerts?: boolean;
    theme?: string;
  }>();
  async function refresh() {
    set(await phone.privacySettings());
  }
  useEffect(() => {
    if (phone?.privacySettings) void phone.privacySettings().then(set);
  }, [phone]);
  if (!prefs) return null;
  const modes = ['System', 'Light', 'Dark'];
  const mode = Math.max(0, modes.indexOf(prefs.theme ?? 'System'));
  async function chooseTheme() {
    const index = await phone.choose('Theme', modes, mode);
    if (typeof index !== 'number' || !modes[index]) return;
    await phone.setTheme(modes[index]);
    await refresh();
  }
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
      <Pressable
        style={[s.row, s.item]}
        accessibilityRole="button"
        accessibilityLabel="Theme"
        accessibilityValue={{ text: modes[mode] }}
        disabled={busy}
        onPress={() => apply(chooseTheme)}
      >
        <Text style={[s.strong, s.fill]}>Theme</Text>
        <Text style={s.body}>{modes[mode]}</Text>
        <Icon name="down" size={18} color={c.muted} />
      </Pressable>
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
          <Text style={s.small}>Replies and approvals while running in the background.</Text>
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
      {prefs.alerts && (
        <View style={s.row}>
          <View style={s.fill}>
            <Text style={s.strong}>Connection alerts</Text>
            <Text style={s.small}>Only after repeated failures for at least 90 seconds.</Text>
          </View>
          <Switch
            accessibilityLabel="Connection alerts"
            trackColor={{ true: c.blue }}
            thumbColor={c.white}
            disabled={busy}
            value={!!prefs.connectionAlerts}
            onValueChange={(enabled) =>
              apply(async () => {
                phone.connectionAlerts(enabled);
                await refresh();
              })
            }
          />
        </View>
      )}
    </View>
  );
}
