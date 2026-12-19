import { useLayoutEffect, useRef, useState } from 'react';

const frameMs = 16;
const windowMs = 64;

// Reveal whole words only. The next ASCII letter/digit after whitespace is a
// grapheme boundary even on Hermes builds without Intl.Segmenter. Do not
// subdivide unbroken runs, emoji sequences or combining marks.
function advance(text: string, from: number, frames: number) {
  const length = text.length - from;
  if (frames <= 1 || length < 24) return text;
  const target = from + Math.ceil(length / frames);
  for (let i = target; i < Math.min(target + 48, text.length); i++) {
    if (/\s/.test(text.charAt(i - 1)) && /[a-z0-9]/i.test(text.charAt(i))) return text.slice(0, i);
  }
  return text;
}

// Only append-only bursts are animated. Set one absolute deadline for the
// entire burst, including any deltas arriving before it drains.
export function useStreamText(source: string) {
  const text = /[\ud800-\udbff]$/.test(source) ? source.slice(0, -1) : source;
  const [visible, setVisible] = useState(() => advance(text, 0, 4));
  const cursor = useRef({
    target: text,
    shown: visible,
    until: 0,
    timer: undefined as ReturnType<typeof setTimeout> | undefined,
  });

  useLayoutEffect(() => {
    const current = cursor.current;
    return () => {
      clearTimeout(current.timer);
      current.timer = undefined;
    };
  }, []);

  useLayoutEffect(() => {
    const current = cursor.current;
    const replace = !text.startsWith(current.target);
    current.target = text;
    function paint(value: string) {
      current.shown = value;
      setVisible(value);
    }
    if (replace) {
      clearTimeout(current.timer);
      current.timer = undefined;
      paint(text);
      return;
    }
    if (current.shown === text || current.timer !== undefined) return;
    if (text.length - current.shown.length < 24) {
      paint(text);
      return;
    }
    current.until = Date.now() + windowMs;
    function tick() {
      const left = current.until - Date.now();
      paint(advance(current.target, current.shown.length, Math.ceil(left / frameMs)));
      current.timer =
        current.shown === current.target ? undefined : setTimeout(tick, Math.min(frameMs, left));
    }
    current.timer = setTimeout(tick, frameMs);
  }, [text]);
  // Never let a stale frame survive an authoritative rewrite.
  return text.startsWith(visible) ? visible : text;
}
