import React from 'react';
import { useColorScheme, Pressable, StyleSheet, Text, View } from 'react-native';
import Svg, { Defs, LinearGradient, Path, Rect, Stop } from 'react-native-svg';

const light = {
  paper: '#F7F8FB',
  white: '#FFFFFF',
  surface: '#FFFFFF',
  onPrimary: '#FFFFFF',
  danger: '#FFEBE8',
  notice: '#FFF1D9',
  ink: '#1C2432',
  muted: '#52617A',
  blue: '#255AC3',
  wash: '#E9EDF4',
  pale: '#DBE7FF',
  border: '#D8DCE3',
  green: '#247B61',
  red: '#BA1A1A',
};

const dark: typeof light = {
  paper: '#10141C',
  surface: '#1A202B',
  white: '#FFFFFF',
  ink: '#E6EBF7',
  muted: '#ADBBD3',
  blue: '#ABC6FF',
  onPrimary: '#072C67',
  wash: '#242D3C',
  pale: '#203960',
  border: '#3E4B60',
  green: '#80D8B0',
  red: '#FFB4AD',
  danger: '#522622',
  notice: '#46371F',
};

// Build each immutable stylesheet once per palette. Subscribing at the component
// keeps memoized Markdown and virtualized rows current without remounting a chat.
export function themed<T>(factory: (palette: typeof light) => T) {
  const day = factory(light);
  const night = factory(dark);
  return function useThemed() {
    return useColorScheme() === 'dark' ? night : day;
  };
}

const paths = {
  Home: 'M3 10 12 3l9 7v10a1 1 0 0 1-1 1h-5v-7H9v7H4a1 1 0 0 1-1-1Z',
  Chats: 'M8 18H5l-3 3V7a3 3 0 0 1 3-3h14a3 3 0 0 1 3 3v8a3 3 0 0 1-3 3H8M7 9h10M7 13h6',
  Inbox: 'M2 14 6 4h12l4 10v6H2ZM2 14h6l2 3h4l2-3h6',
  More: 'M4 4h6v6H4ZM14 4h6v6h-6ZM4 14h6v6H4ZM14 14h6v6h-6Z',
  back: 'M20 12H4m7-7-7 7 7 7',
  copy: 'M8 8h12v13H8zM15 5V3H3v13h2',
  check: 'm4 12 5 5L20 6',
  down: 'm6 9 6 6 6-6',
  settings: 'M3 7h4m4 0h10M3 17h10m4 0h4M7 5h4v4H7zM13 15h4v4h-4z',
  next: 'm9 6 6 6-6 6',
  add: 'M12 4v16M4 12h16',
  send: 'M12 20V4m-7 7 7-7 7 7',
  refresh: 'M20 10a8 8 0 1 0 0 5M20 4v6h-6',
  agents:
    'M16 20v-2a5 5 0 0 0-5-5H7a5 5 0 0 0-5 5v2M13 6a4 4 0 1 1-8 0 4 4 0 0 1 8 0ZM17 3a4 4 0 0 1 0 7m1 4q4 0 4 6',
  device: 'M7 2h10q2 0 2 2v16q0 2-2 2H7q-2 0-2-2V4q0-2 2-2Zm4 17h2',
  plug: 'm3 21 5-5m1-8 7 7-2 2a5 5 0 0 1-7-7Zm-1-1 9 9M12 9l5-5m-2 8 5-5',
  models: 'm2 7 10-5 10 5-10 5Zm0 5 10 5 10-5M2 17l10 5 10-5',
  memory: 'M5 4h14v17l-7-5-7 5zM9 8h6M9 11h4',
  skill: 'm12 2 3 7 7 3-7 3-3 7-3-7-7-3 7-3z',
  cloud: 'M7 19a5 5 0 1 1-1-10 7 7 0 0 1 13 1 4.5 4.5 0 0 1-1 9Z',
  search: 'M17 10a7 7 0 1 1-14 0 7 7 0 1 1 14 0Zm-2 5 6 6',
  close: 'm6 6 12 12M6 18 18 6',
  compose: 'M12 4H5a2 2 0 0 0-2 2v13a2 2 0 0 0 2 2h13a2 2 0 0 0 2-2v-7M9 15l1-4L19 2l3 3-9 9-4 1z',
  share: 'M9 12H4m3-3-3 3 3 3M11 6h6a3 3 0 0 1 0 6h-5m2-3-3 3 3 3M9 18h8',
  file: 'M20 11 11 20a6 6 0 0 1-8-8l10-10a4 4 0 0 1 6 6L9 18a2 2 0 0 1-3-3l9-9',
  scan: 'M3 8V3h5m8 0h5v5m0 8v5h-5m-8 0H3v-5M7 7h3v3H7Zm7 0h3v3h-3ZM7 14h3v3H7Zm7 0h3v3m-3 0v.1',
  shield: 'm12 2 8 3v7q0 6-8 10-8-4-8-10V5Zm-4 9 3 3 5-5',
};

type IconName = keyof typeof paths;
export function Icon({ name, color, size = 20 }: { name: IconName; color?: string; size?: number }) {
  const { c } = useDesign();
  return (
    <Svg width={size} height={size} viewBox="0 0 24 24">
      <Path
        d={paths[name]}
        stroke={color ?? c.blue}
        strokeWidth={1.8}
        strokeLinejoin="round"
        strokeLinecap="round"
        fill="none"
      />
    </Svg>
  );
}

export function Brand() {
  const { s } = useDesign();
  return (
    <View style={s.row}>
      <Svg width={29} height={29} viewBox="0 0 40 40">
        <Defs>
          <LinearGradient id="thread">
            <Stop offset="0" stopColor="#E34234" />
            <Stop offset="0.5" stopColor="#E3A018" />
            <Stop offset="1" stopColor="#E34234" />
          </LinearGradient>
        </Defs>
        <Rect width={40} height={40} rx={10.8} fill="url(#thread)" />
        <Path transform="translate(-1.5 -.5)" d="M13 8h4v14l8-8h5l-8 8 8 10h-5l-6-7-2 2v5h-4z" fill="#fff" />
      </Svg>
      <Text style={s.brand}>Kautuka</Text>
    </View>
  );
}

type ButtonProps = {
  label: string;
  onPress(): void;
  icon?: IconName;
  tone?: 'primary' | 'secondary' | 'danger';
  disabled?: boolean;
  compact?: boolean;
};

export function Button({ label, onPress, icon, disabled, compact, tone = 'primary' }: ButtonProps) {
  const { c, s } = useDesign();
  const color =
    disabled && !compact ? c.muted : tone === 'danger' ? c.red : tone === 'secondary' ? c.blue : c.onPrimary;
  return (
    <Pressable
      accessibilityRole="button"
      accessibilityLabel={label}
      android_ripple={{ color: tone === 'primary' ? '#FFFFFF36' : '#768BA736', borderless: false }}
      accessibilityState={{ disabled: Boolean(disabled) }}
      disabled={disabled}
      onPress={onPress}
      style={({ pressed }) => [
        s.button,
        tone === 'secondary' && s.secondary,
        tone === 'danger' && s.danger,
        compact && s.compact,
        compact && tone === 'secondary' && s.plain,
        pressed && s.pressed,
        disabled && (compact ? s.disabled : s.inactive),
      ]}
    >
      {icon && <Icon name={icon} color={color} />}
      {!compact && <Text style={[s.buttonLabel, { color }]}>{label}</Text>}
    </Pressable>
  );
}

export function Row({
  leading,
  title,
  detail,
  onPress,
  disabled,
}: {
  leading?: React.ReactNode;
  title: string;
  detail?: string;
  onPress(): void;
  disabled?: boolean;
}) {
  const { c, s } = useDesign();
  return (
    <Pressable
      accessibilityRole="button"
      accessibilityLabel={title}
      disabled={disabled}
      onPress={onPress}
      style={({ pressed }) => [s.row, s.item, pressed && s.pressed, disabled && s.disabled]}
    >
      {leading}
      <View style={s.fill}>
        <Text style={s.strong}>{title}</Text>
        {!!detail && <Text style={s.small}>{detail}</Text>}
      </View>
      <Icon name="next" color={c.muted} />
    </Pressable>
  );
}

export const useDesign = themed((c) => ({
  c,
  s: StyleSheet.create({
    fill: { flex: 1 },
    root: { flex: 1, backgroundColor: c.paper },
    canvas: { flex: 1, width: '100%', maxWidth: 760, alignSelf: 'center' },
    body: { color: c.ink, fontSize: 15, lineHeight: 22 },
    strong: { color: c.ink, fontSize: 15, fontWeight: '500', lineHeight: 21, letterSpacing: -0.1 },
    small: { color: c.muted, fontSize: 13, lineHeight: 18 },
    hero: { color: c.ink, fontSize: 20, fontWeight: '500', letterSpacing: -0.45, lineHeight: 30 },
    heading: { color: c.ink, fontSize: 17, fontWeight: '500', lineHeight: 24, letterSpacing: -0.25 },
    brand: { fontSize: 19, letterSpacing: -0.45, fontWeight: '500', color: c.ink },
    row: { flexDirection: 'row', alignItems: 'center', gap: 10 },
    gap: { gap: 12 },
    section: { gap: 14, padding: 16 },
    item: {
      minHeight: 50,
      paddingVertical: 9,
      borderBottomWidth: StyleSheet.hairlineWidth,
      borderColor: c.border,
    },
    card: {
      padding: 15,
      gap: 10,
      backgroundColor: c.surface,
      borderRadius: 16,
      borderWidth: StyleSheet.hairlineWidth,
      borderColor: c.border,
    },
    button: {
      minHeight: 48,
      paddingHorizontal: 16,
      paddingVertical: 9,
      backgroundColor: c.blue,
      borderRadius: 26,
      overflow: 'hidden',
      flexDirection: 'row',
      alignItems: 'center',
      justifyContent: 'center',
      gap: 9,
    },
    buttonLabel: {
      fontSize: 14,
      fontWeight: '500',
      flexShrink: 1,
      textAlign: 'center',
    },
    plain: { backgroundColor: 'transparent' },
    compact: { width: 48, minHeight: 48, paddingHorizontal: 0 },
    secondary: { backgroundColor: c.pale },
    danger: { backgroundColor: c.danger },
    inactive: { backgroundColor: c.wash },
    disabled: { opacity: 0.48 },
    pressed: { opacity: 0.68 },
    input: {
      backgroundColor: c.surface,
      borderWidth: 1,
      borderColor: c.border,
      borderRadius: 12,
      paddingHorizontal: 12,
      paddingVertical: 9,
      fontSize: 15,
      minHeight: 48,
      color: c.ink,
    },
  }),
}));
