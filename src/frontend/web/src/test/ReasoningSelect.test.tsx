import { ReasoningSelect } from '@/features/settings/components/ReasoningSelect';
import { fireEvent, render, screen } from '@testing-library/react';
import { expect, it, vi } from 'vitest';

const reasoning = vi.hoisted(() => vi.fn());
vi.mock('@/features/settings/api/settingsAdmin', () => ({ settingsAdmin: { reasoning } }));

it('shows only discovered levels and the inherited model setting', async () => {
  reasoning.mockResolvedValue({ data: { levels: ['off', 'on'], default: 'on' } });
  const change = vi.fn();
  render(<ReasoningSelect modelId="gemma" inherited="off" onChange={change} />);
  const select = await screen.findByRole('combobox', { name: 'Reasoning' });
  expect(reasoning).toHaveBeenCalledWith({ modelId: 'gemma' });
  expect(screen.getByText('Inherit from model (Off)')).toBeTruthy();
  expect(screen.queryByText('High')).toBeNull();
  fireEvent.change(select, { target: { value: 'on' } });
  expect(change).toHaveBeenCalledWith('on');
});

it('keeps saved choices editable when metadata cannot be fetched', async () => {
  reasoning.mockRejectedValue(new Error('unavailable'));
  const change = vi.fn();
  render(<ReasoningSelect providerId="local" modelName="unknown" value="high" onChange={change} />);
  const select = screen.getByRole('combobox', { name: 'Reasoning' });
  expect(screen.getByText('High (saved)')).toBeTruthy();
  fireEvent.change(select, { target: { value: '' } });
  expect(change).toHaveBeenCalledWith('');
});
