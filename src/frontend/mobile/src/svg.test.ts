import { inlineStyles } from 'react-native-svg/css';
import { parse } from 'react-native-svg';

test('SVG selectors style only matching shapes', () => {
  const root = parse('<svg><style>.accent { fill: red; }</style><rect class="accent"/><circle/></svg>', inlineStyles);
  const shapes = root?.children.slice(1);
  expect(shapes).toHaveLength(2);
  expect(shapes?.[0]).toMatchObject({ props: { style: { fill: 'red' } } });
  expect(shapes?.[1]).not.toHaveProperty('props.style.fill');
});
