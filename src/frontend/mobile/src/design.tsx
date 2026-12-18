import React from 'react';
import { useColorScheme, Pressable, StyleSheet, Text, View } from 'react-native';
import Svg, { Defs, LinearGradient, Path, Rect, Stop } from 'react-native-svg';

const light = {
  paper: '#FBFBFA',
  white: '#FFFFFF',
  surface: '#FFFFFF',
  onPrimary: '#FFFFFF',
  danger: '#FFEBE8',
  notice: '#FFF1D9',
  ink: '#102448',
  muted: '#52617A',
  blue: '#1858E8',
  wash: '#EEF2F8',
  pale: '#E7EFFF',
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
  scan: 'M3 8V3h5m8 0h5v5m0 8v5h-5m-8 0H3v-5M7 7h3v3H7Zm7 0h3v3h-3ZM7 14h3v3H7Zm7 0h3v3m-3 0v.1',
  shield: 'm12 2 8 3v7q0 6-8 10-8-4-8-10V5Zm-4 9 3 3 5-5',
};

type IconName = keyof typeof paths;
export function Icon({ name, color, size = 22 }: { name: IconName; color?: string; size?: number }) {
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
      <Svg width={36} height={36} viewBox="0 0 40 40">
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
  const color = tone === 'danger' ? c.red : tone === 'secondary' ? c.blue : c.onPrimary;
  return (
    <Pressable
      accessibilityRole="button"
      accessibilityLabel={label}
      accessibilityState={{ disabled: Boolean(disabled) }}
      disabled={disabled}
      onPress={onPress}
      style={({ pressed }) => [
        s.button,
        tone === 'secondary' && s.secondary,
        tone === 'danger' && s.danger,
        compact && s.compact,
        pressed && s.pressed,
        disabled && s.disabled,
      ]}
    >
      {icon && <Icon name={icon} color={color} />}
      {!compact && <Text style={[s.buttonLabel, { color }]}>{label}</Text>}
    </Pressable>
  );
}

export function Row({
  title,
  detail,
  onPress,
  disabled,
}: {
  title: string;
  detail?: string;
  onPress(): void;
  disabled?: boolean;
}) {
  const { c, s } = useDesign();
  return (
    <Pressable
      accessibilityRole="button"
      disabled={disabled}
      onPress={onPress}
      style={({ pressed }) => [s.row, s.item, pressed && s.pressed, disabled && s.disabled]}
    >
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
    body: { color: c.ink, fontSize: 16, lineHeight: 24 },
    strong: { color: c.ink, fontSize: 17, fontWeight: '600', lineHeight: 24 },
    small: { color: c.muted, fontSize: 14, lineHeight: 21 },
    hero: {
      color: c.ink,
      fontSize: 32,
      fontWeight: '700',
      letterSpacing: -0.9,
      lineHeight: 40,
    },
    heading: {
      color: c.ink,
      fontSize: 21,
      fontWeight: '700',
      letterSpacing: -0.3,
      lineHeight: 28,
    },
    brand: { fontSize: 22, letterSpacing: -0.6, fontWeight: '700', color: c.ink },
    row: { flexDirection: 'row', alignItems: 'center', gap: 10 },
    gap: { gap: 12 },
    section: { gap: 20, padding: 20 },
    item: {
      minHeight: 56,
      paddingVertical: 13,
      borderBottomWidth: StyleSheet.hairlineWidth,
      borderColor: c.border,
    },
    card: {
      padding: 18,
      gap: 12,
      backgroundColor: c.surface,
      borderRadius: 18,
      borderWidth: 1,
      borderColor: c.border,
    },
    button: {
      minHeight: 50,
      paddingHorizontal: 18,
      paddingVertical: 12,
      backgroundColor: c.blue,
      borderRadius: 14,
      flexDirection: 'row',
      alignItems: 'center',
      justifyContent: 'center',
      gap: 9,
    },
    buttonLabel: {
      fontSize: 16,
      fontWeight: '600',
      flexShrink: 1,
      textAlign: 'center',
    },
    compact: { width: 48, minHeight: 48, paddingHorizontal: 0 },
    secondary: { backgroundColor: c.pale },
    danger: { backgroundColor: c.danger },
    disabled: { opacity: 0.48 },
    pressed: { opacity: 0.68 },
    input: {
      backgroundColor: c.surface,
      borderWidth: 1,
      borderColor: c.border,
      borderRadius: 14,
      paddingHorizontal: 15,
      paddingVertical: 12,
      fontSize: 16,
      minHeight: 50,
      color: c.ink,
    },
  }),
}));
