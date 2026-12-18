import React, { useEffect, useState } from 'react';
import { Alert, NativeModules, PermissionsAndroid, Platform, Text, View } from 'react-native';
import { Button, s } from './design';

const phone = NativeModules.Kautuka;
export function Privacy() {
  const [prefs, set] = useState<{ lock: boolean; alerts: boolean }>();
  async function refresh() {
    set(await phone.privacySettings());
  }
  useEffect(() => {
    if (phone?.privacySettings) void refresh();
  }, []);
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
      <Text style={s.small}>Unlock with biometrics or your screen lock when you return.</Text>
      <Button
        tone="secondary"
        label={prefs.lock ? 'Turn off app lock' : 'Turn on app lock'}
        onPress={changeLock}
      />
      <Text style={s.small}>
        Get alerts for the open chat, new requests and lost connections while Kautuka runs in the background.
        Android may pause delivery. Message contents stay private.
      </Text>
      <Button
        tone="secondary"
        label={prefs.alerts ? 'Turn off notifications' : 'Turn on notifications'}
        onPress={toggle}
      />
    </View>
  );
}
