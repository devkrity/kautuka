import { useState } from 'react';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { HelperSetupSection } from '@/features/settings/components/HelperSetupSection';
import type { HelperSetupSettings } from '@/features/settings/types/settingsTypes';
import { RegionalPicker } from '@/features/settings/components/RegionalPicker';

vi.mock('@/lib/apiClient', () => ({ apiClient: { get: vi.fn(async () => ({ data: { languages: { 'en-AU': 'English (Australia)', 'fr-FR': 'French (France)' }, zones: { 'Australia/Brisbane': 'Australia/Brisbane (UTC+10:00)' } } })) } }));

function Instructions() {
  const defaults = { identity: 'You are {helper_name}.', approval: 'Ask before acting.', network: 'Respect website permissions.' };
  const [setup, setSetup] = useState<HelperSetupSettings>({ version: 1, sections: { ...defaults }, defaults });
  return <><HelperSetupSection setup={setup} onChange={setSetup} /><output data-testid="draft">{setup.sections.approval}</output></>;
}

describe('understandable helper settings', () => {
  it('starts with plain behaviour guidance and reveals only one wording field when asked', () => {
    render(<Instructions />);
    expect(screen.getByRole('heading', { name: 'How helpers work' })).toBeInTheDocument();
    expect(screen.getByText('Names, personality, language and time are filled in automatically')).toBeInTheDocument();
    expect(screen.queryAllByRole('textbox')).toHaveLength(0);
    expect(screen.queryByRole('button', { name: /^Save$/ })).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /Customise the shared wording/ }));
    expect(screen.getAllByRole('textbox')).toHaveLength(1);
    fireEvent.change(screen.getByRole('textbox'), { target: { value: 'Ask the person first.' } });
    expect(screen.getByTestId('draft')).toHaveTextContent('Ask the person first.');
    fireEvent.click(screen.getByRole('button', { name: 'Restore this part' }));
    expect(screen.getByRole('textbox')).toHaveValue('Ask before acting.');
    expect(screen.getByText(/Save All Changes and Discard Changes/)).toBeInTheDocument();
  });

  it('lets people search for a language name and saves the standard tag only after choosing', async () => {
    const chosen = vi.fn();
    render(<RegionalPicker label="Language and region" value="en-AU" kind="languages" onChange={chosen} />);
    const input = screen.getByRole('combobox');
    await waitFor(() => expect(input).toHaveValue('English (Australia)'));
    fireEvent.focus(input);
    fireEvent.change(input, { target: { value: 'French' } });
    expect(chosen).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('option', { name: 'French (France)' }));
    expect(chosen).toHaveBeenCalledWith('fr-FR');
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument();
  });

  it('shows a city and UTC difference and supports the organization default', async () => {
    const chosen = vi.fn();
    render(<RegionalPicker label="Your time zone" value="Australia/Brisbane" kind="zones" onChange={chosen} allowDefault />);
    const input = screen.getByRole('combobox');
    await waitFor(() => expect(input).toHaveValue('Brisbane · Australia (UTC+10:00)'));
    fireEvent.focus(input);
    fireEvent.click(screen.getByRole('option', { name: 'Use organization time zone' }));
    expect(chosen).toHaveBeenCalledWith('');
  });
});
