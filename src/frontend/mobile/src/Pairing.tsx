import React, { useEffect, useState } from 'react';
import {
  ActivityIndicator,
  DeviceEventEmitter,
  NativeModules,
  ScrollView,
  StyleSheet,
  Text,
  TextInput,
  View,
} from 'react-native';
import Svg, { Circle, Path, Rect } from 'react-native-svg';
import type { MobileClient, Snapshot } from './client';
import { Brand, Button, Icon, useDesign, themed } from './design';
import { Disconnect } from './Actions';

export type Operations = {
  client: MobileClient;
  snapshot: Snapshot;
  busy: boolean;
  run(work: () => Promise<void>): void;
};

function PairIllustration() {
  const { c } = useDesign();
  return (
    <Svg viewBox="0 0 300 136" width="100%" height={136}>
      <Circle cx={150} cy={68} r={64} fill={c.pale} />
      <Path
        d="M37 52h4m-2-2v4M266 94h6m-3-3v6M239 14h8m-4-4v8"
        stroke="#E3A018"
        strokeWidth={3}
        strokeLinecap="round"
      />
      <Rect x={53} y={32} width={122} height={82} rx={8} fill={c.surface} stroke={c.ink} strokeWidth={3} />
      <Path d="M43 109h142q0 9-11 9H54q-11 0-11-9" fill={c.ink} />
      <Rect x={63} y={42} width={102} height={57} rx={4} fill={c.wash} />
      <Path
        d="M92 50h14v14H92Zm23 0h14v14h-14ZM92 74h14v14H92Zm23 0h7v7h7v7m-14 0v-2"
        stroke={c.ink}
        strokeWidth={4}
        fill="none"
      />
      <Rect x={196} y={18} width={53} height={99} rx={12} stroke={c.ink} strokeWidth={3} fill={c.surface} />
      <Path d="M216 25h13m-12 84h11" stroke={c.ink} strokeWidth={3} strokeLinecap="round" />
      <Circle cx={222} cy={66} r={17} fill={c.blue} />
      <Path
        d="m214 66 6 6 11-12"
        stroke={c.white}
        strokeWidth={3.5}
        strokeLinecap="round"
        strokeLinejoin="round"
        fill="none"
      />
      <Path d="M141 68h53" stroke={c.blue} strokeWidth={3} strokeLinecap="round" strokeDasharray="3 7" />
    </Svg>
  );
}

type Review = { handle: string; peer: string; ownerSignIn: boolean; remainingMs: number };

export function Pairing({ client, snapshot, busy, run }: Operations) {
  const { c, s } = useDesign();
  const styles = useStyles();
  const [manual, setManual] = useState(false);
  const [invitation, setInvitation] = useState('');
  const [review, setReview] = useState<Review | null>(null);

  const { status, user, installation, pairingCode } = snapshot;
  useEffect(() => {
    if (!review) return;
    const timeout = setTimeout(() => {
      NativeModules.Kautuka.dismissInvitation(review.handle);
      setReview(null);
    }, review.remainingMs);
    return () => clearTimeout(timeout);
  }, [review]);

  useEffect(() => {
    if (status !== 'unpaired' || busy || review) return;
    let active = true;
    async function checkInvitation() {
      try {
        const next: Review | null = await NativeModules.Kautuka.invitationReview();
        if (active && next) setReview(next);
      } catch {
        // Older native builds still support scanning and pasting.
      }
    }
    const listener = DeviceEventEmitter.addListener('KautukaInvitation', checkInvitation);
    void checkInvitation();
    return () => {
      active = false;
      listener.remove();
    };
  }, [status, busy, review]);

  function connect(code: string) {
    if (!code.trim() || code.trim().startsWith('review:')) return Promise.resolve();
    setInvitation('');
    return client.pair(code.trim());
  }

  return (
    <ScrollView keyboardShouldPersistTaps="handled" contentContainerStyle={[s.section, styles.pair]}>
      <Brand />
      <PairIllustration />
      {status === 'revoked' ? (
        <>
          <Text style={s.hero}>Access unavailable</Text>
          <Text style={s.body}>
            If the owner paused access, try again after it resumes. To pair a different account, disconnect
            this phone first.
          </Text>
          <Button disabled={busy} label="Try again" onPress={() => run(() => client.refresh())} />
          <Disconnect client={client} busy={busy} snapshot={snapshot} run={run} />
        </>
      ) : status === 'confirm' ? (
        <>
          <View style={s.gap}>
            <Text accessibilityRole="header" style={s.hero}>
              Check the numbers
            </Text>
            {!!installation && (
              <Text style={s.strong}>{[installation, user].filter(Boolean).join(' · ')}</Text>
            )}
            <Text style={s.body}>
              Open Devices in your Kautuka profile on the computer, or Inbox on an already paired phone.
              Approve only if the numbers match.
            </Text>
            <Text style={styles.code}>{pairingCode}</Text>
          </View>
          <Button
            label="I approved this phone"
            disabled={busy || !pairingCode}
            onPress={() => run(() => client.confirm())}
          />
          <Button
            label="Cancel connection"
            tone="secondary"
            disabled={busy}
            onPress={() => run(() => client.disconnect())}
          />
        </>
      ) : status === 'pairing' || status === 'connecting' ? (
        <>
          <ActivityIndicator color={c.blue} size="large" />
          <Text accessibilityLiveRegion="polite" style={s.heading}>
            {status === 'pairing' ? 'Checking invitation…' : 'Connecting to Kautuka…'}
          </Text>
          {status === 'pairing' && (
            <Text style={s.body}>
              If Tailscale opens, approve only kautuka-mobile in your own network. Return here after signing
              in.
            </Text>
          )}
          {!busy && <Button label="Cancel" tone="secondary" onPress={() => run(() => client.disconnect())} />}
        </>
      ) : review ? (
        <>
          <View style={s.gap}>
            <Text accessibilityRole="header" style={s.hero}>
              Review invitation
            </Text>
            <Text style={s.body}>
              Only continue if you expected this invitation. Check the private address with the owner before
              connecting.
            </Text>
            <Text style={s.strong}>{review.peer}</Text>
            <Text style={s.body}>
              {review.ownerSignIn
                ? 'This opens Tailscale sign-in. Continue only if you own the network.'
                : 'This adds your phone to the owner’s private network for Kautuka.'}
            </Text>
          </View>
          <Button
            label="Connect this phone"
            disabled={busy}
            onPress={() =>
              run(async () => {
                setReview(null);
                setInvitation('');
                setManual(false);
                await client.pair(review.handle);
              })
            }
          />
          <Button
            label="Dismiss invitation"
            tone="secondary"
            disabled={busy}
            onPress={() => {
              NativeModules.Kautuka.dismissInvitation(review.handle);
              setReview(null);
            }}
          />
        </>
      ) : (
        <>
          <View style={s.gap}>
            <Text accessibilityRole="header" style={s.hero}>
              Connect your phone
            </Text>
            <Text style={s.body}>
              In Kautuka on your computer, open Your Profile, then Devices. Scan the QR code or paste a
              private invitation from the owner.
            </Text>
          </View>
          {manual ? (
            <View style={s.gap}>
              <TextInput
                accessibilityLabel="Invitation"
                autoCapitalize="none"
                autoCorrect={false}
                autoComplete="off"
                importantForAutofill="no"
                secureTextEntry
                value={invitation}
                onChangeText={setInvitation}
                editable={!busy}
                placeholder="Paste invitation"
                placeholderTextColor={c.muted}
                style={s.input}
                onSubmitEditing={() => run(() => connect(invitation))}
              />
              <Button
                disabled={busy || !invitation.trim()}
                label="Continue"
                onPress={() => run(() => connect(invitation))}
              />
              <Button
                disabled={busy}
                label="Back to scanning"
                tone="secondary"
                onPress={() => {
                  setInvitation('');
                  setManual(false);
                }}
              />
            </View>
          ) : (
            <View style={s.gap}>
              <Button
                icon="scan"
                disabled={busy}
                label="Scan QR code"
                onPress={() =>
                  run(async () => {
                    const code: string | null = await NativeModules.Kautuka.scanInvitation();
                    if (code) await connect(code);
                  })
                }
              />
              <Button
                disabled={busy}
                label="Paste invitation"
                tone="secondary"
                onPress={() => setManual(true)}
              />
            </View>
          )}
          <View style={s.row}>
            <Icon name="shield" color={c.green} />
            <Text style={[s.small, s.fill]}>
              Only use invitations from someone you trust. Keep your code private.
            </Text>
          </View>
        </>
      )}
    </ScrollView>
  );
}

const useStyles = themed((c) =>
  StyleSheet.create({
    pair: { paddingHorizontal: 26, paddingTop: 28, gap: 26 },
    code: {
      fontSize: 32,
      fontWeight: '700',
      color: c.ink,
      textAlign: 'center',
      letterSpacing: 4,
      fontVariant: ['tabular-nums'],
      padding: 20,
      backgroundColor: c.pale,
      borderRadius: 18,
    },
  }),
);
