import { useEffect, useId, useRef, useState } from 'react';
import { ChevronDown, Check } from 'lucide-react';
import { apiClient } from '@/lib/apiClient';
import { Input } from '@/components/ui/input';

export interface RegionalChoices { languages: Record<string, string>; zones: Record<string, string> }

function displayName(kind: 'languages' | 'zones', id: string, name: string): string {
  if (kind === 'languages' || !id.includes('/')) return name;
  const parts = id.split('/');
  return `${parts.slice(1).join(' / ').replace(/_/g, ' ')} · ${parts[0]} ${name.slice(name.lastIndexOf('(UTC'))}`;
}

export function RegionalPicker({ label, value, onChange, kind, allowDefault = false }: Readonly<{
  label: string; value: string; onChange: (value: string) => void; kind: 'languages' | 'zones'; allowDefault?: boolean;
}>) {
  const id = useId();
  const list = useRef<HTMLDivElement>(null);
  const [choices, setChoices] = useState<Record<string, string>>({});
  const [error, setError] = useState('');
  const [loaded, setLoaded] = useState(false);
  const [open, setOpen] = useState(false);
  const [search, setSearch] = useState('');
  const [active, setActive] = useState(0);
  useEffect(() => {
    let current = true;
    apiClient.get<RegionalChoices>('/settings/regional-choices', { params: kind === 'zones' ? { timeZone: value } : {} })
      .then(response => { if (current) { setChoices(response.data[kind]); setLoaded(true); setError(''); } })
      .catch(() => { if (current) setError('Could not load the choices. Please try again.'); });
    return () => { current = false; };
  }, [kind, value]);
  const selected = choices[value] ? displayName(kind, value, choices[value]) : value;
  const options = [
    ...(allowDefault ? [['', 'Use organization time zone']] : []),
    ...Object.entries(choices).map(([key, name]) => [key, displayName(kind, key, name)]),
  ].filter(([key, name]) => `${key} ${name}`.toLocaleLowerCase().includes(search.toLocaleLowerCase()));
  useEffect(() => {
    if (open) list.current?.querySelector('[data-active="true"]')?.scrollIntoView?.({ block: 'nearest' });
  }, [open, active, search]);
  const choose = (key: string) => { onChange(key); setOpen(false); setSearch(''); setActive(0); };
  return <div className="relative space-y-1">
    <label htmlFor={id} className="block text-sm font-medium">{label}</label>
    <div className="relative">
      <Input id={id} role="combobox" aria-expanded={open} aria-controls={`${id}-choices`} aria-autocomplete="list" aria-activedescendant={open && options[active] ? `${id}-option-${active}` : undefined}
        value={open ? search : selected} placeholder={allowDefault ? 'Use organization time zone' : loaded ? 'Choose from the list' : 'Loading choices…'}
        onFocus={() => { setOpen(true); setSearch(''); setActive(0); }} onBlur={() => { setOpen(false); setSearch(''); }}
        onChange={event => { setSearch(event.target.value); setActive(0); setOpen(true); }}
        onKeyDown={event => {
          if (event.key === 'Escape') { setOpen(false); setSearch(''); }
          if (event.key === 'ArrowDown') { event.preventDefault(); setOpen(true); setActive(Math.min(active + 1, options.length - 1)); }
          if (event.key === 'ArrowUp') { event.preventDefault(); setActive(Math.max(0, active - 1)); }
          if (event.key === 'Enter' && open && options[active]) { event.preventDefault(); choose(options[active][0]); }
        }} className="pr-8" />
      <ChevronDown aria-hidden="true" className="pointer-events-none absolute right-3 top-3 h-4 w-4 text-muted-foreground" />
    </div>
    {open && <div ref={list} id={`${id}-choices`} role="listbox" aria-label={label} className="absolute z-30 mt-1 max-h-64 w-full overflow-y-auto rounded-lg border border-border bg-popover p-1 shadow-lg">
      {options.map(([key, name], index) => <button key={key} id={`${id}-option-${index}`} type="button" role="option" data-active={active === index} aria-selected={value === key} tabIndex={-1} onMouseDown={event => event.preventDefault()} onClick={() => choose(key)}
        className={`flex w-full items-center justify-between gap-2 rounded px-3 py-2 text-left text-sm hover:bg-accent ${active === index ? 'bg-accent' : ''}`}>
        <span>{name}</span>{value === key && <Check aria-hidden="true" className="h-4 w-4 shrink-0" />}
      </button>)}
      {options.length === 0 && <p className="px-3 py-2 text-sm text-muted-foreground">No matches. Try a language, country or city.</p>}
    </div>}
    {loaded && value && !choices[value] && <p role="alert" className="text-sm text-destructive">The saved value “{value}” is not recognised. Choose a replacement. {kind === 'zones' ? 'Chats currently use UTC.' : 'Chats currently use US English.'}</p>}
    {error && <p role="alert" className="text-sm text-destructive">{error}</p>}
  </div>;
}
