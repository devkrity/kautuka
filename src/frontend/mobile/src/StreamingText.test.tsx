import React from 'react';
import { marked } from 'marked';
import { act, create, type ReactTestRenderer, type ReactTestRendererJSON } from 'react-test-renderer';
import { StreamingRichText } from './RichText';
import { Turn } from './Turn';

let tree: ReactTestRenderer;
function content(node: ReactTestRendererJSON | ReactTestRendererJSON[] | string | null): string {
  if (!node) return '';
  if (typeof node === 'string') return node;
  return (Array.isArray(node) ? node : node.children ?? []).map(content).join('');
}
const read = () => content(tree.toJSON());
const tick = (ms: number) =>
  act(() => {
    jest.advanceTimersByTime(ms);
  });
const burst = 'A wave of words arrives together to form a long reply about the studio move next week.';

beforeEach(() => {
  jest.useFakeTimers();
  act(() => {
    tree = create(<StreamingRichText text="" />);
  });
});
afterEach(() => {
  act(() => tree.unmount());
  jest.restoreAllMocks();
  jest.useRealTimers();
});
function show(text: string) {
  act(() => tree.update(<StreamingRichText text={text} />));
}

it('renders slow deltas immediately and drains a continuous burst without a sliding deadline', () => {
  show('A wave');
  expect(read()).toBe('A wave');
  show(burst);
  tick(16);
  const first = read();
  expect(first.length).toBeGreaterThan(6);
  expect(first.length).toBeLessThan(burst.length);
  expect(burst.startsWith(first)).toBe(true);
  for (let n = 1; n <= 3; n++) {
    show(burst + ' Keep going.'.repeat(n));
    tick(16);
  }
  expect(read()).toBe(burst + ' Keep going.'.repeat(3));
});

it('never introduces a split inside an emoji, a combining mark or an Indic cluster', () => {
  const value = 'Opening 👩🏽‍💻 family 👨‍👩‍👧‍👦 café e\u0301 motion ಕನ್ನಡ words continue in the next paragraph.';
  const boundaries = new Set([0, value.length]);
  for (const match of value.matchAll(/\s(?=[a-z])/gi)) boundaries.add(match.index! + 1);
  show(value);
  for (let n = 0; n < 4; n++) {
    tick(16);
    expect(value.startsWith(read())).toBe(true);
    expect(boundaries.has(read().length)).toBe(true);
  }
  expect(read()).toBe(value);
  show('Hi \ud83d');
  expect(read()).toBe('Hi ');
  show('Hi 😀');
  expect(read()).toBe('Hi 😀');
});

it('immediately replaces both streams and cancels stale frames on redaction and completion', () => {
  function turn(text: string, pending: boolean, reasoning?: string) {
    act(() =>
      tree.update(
        <Turn
          name="Atlas"
          item={{ id: 'answer', role: 'assistant', pending, text, reasoning, reasoningLive: pending }}
        />,
      ),
    );
  }
  turn(burst, true, burst);
  tick(16);
  turn('Hidden', true);
  expect(read()).toContain('Hidden');
  expect(read()).not.toContain('wave');
  tick(120);
  expect(read()).not.toContain('wave');
  turn('Hidden ' + burst, true);
  turn('**Final** reply', false);
  expect(read()).toContain('Final reply');
  tick(120);
  expect(read()).not.toContain('Hidden');
});

it('keeps live reasoning bounded with the newest words and expands the full text on demand', () => {
  const reasoning = 'First line. ' + 'Middle line.\n'.repeat(507) + 'Last line.';
  act(() => tree.update(<Turn name="Atlas" item={{
    id: 'answer', role: 'assistant', pending: true, text: '', reasoning, reasoningLive: true,
  }} />));
  expect(read()).toContain('Last line.');
  expect(read()).not.toContain('First line.');
  act(() => tree.root.findByProps({ accessibilityLabel: 'Reasoning' }).props.onPress());
  tick(100);
  expect(read()).toContain(reasoning);
});

it('lexes stable paragraphs once and leaves the changing tail and incomplete fences inert', () => {
  const lexer = jest.spyOn(marked, 'lexer');
  const prefix = '**First**\n\n';
  show(prefix + 'a');
  show(prefix + 'another');
  show(prefix + 'another\n\nnext');
  expect(lexer.mock.calls.map(([value]) => value)).toEqual(['**First**', 'another']);
  const code = '\x60\x60\x60js\n\n[run](https://example.org)\n\n';
  show(prefix + 'another\n\n' + code);
  tick(100);
  expect(read()).toContain(code);
  expect(lexer).toHaveBeenCalledTimes(2);
  expect(tree.root.findAllByProps({ accessibilityRole: 'link' })).toHaveLength(0);
  expect(tree.root.findAllByProps({ accessibilityLabel: 'Copy code' })).toHaveLength(0);
});

it('activates links and copy actions only when the complete message is final', () => {
  const text = 'Visit https://example.org\n\n\x60\x60\x60\nhello\n\x60\x60\x60';
  const turn = (pending: boolean) =>
    act(() => tree.update(<Turn name="Atlas" item={{ id: 'answer', role: 'assistant', pending, text }} />));
  turn(true);
  tick(100);
  expect(tree.root.findAllByProps({ accessibilityRole: 'link' })).toHaveLength(0);
  expect(tree.root.findAllByProps({ accessibilityLabel: 'Copy response' })).toHaveLength(0);
  turn(false);
  expect(tree.root.findAllByProps({ accessibilityRole: 'link' }).length).toBeGreaterThan(0);
  expect(tree.root.findAllByProps({ accessibilityLabel: 'Copy response' }).length).toBeGreaterThan(0);
  expect(tree.root.findAllByProps({ accessibilityLabel: 'Copy code' }).length).toBeGreaterThan(0);
});
