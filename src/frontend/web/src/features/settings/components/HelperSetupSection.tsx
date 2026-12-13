import { useState } from 'react';
import { ChevronDown, ChevronUp, Globe, ShieldCheck, NotebookPen, FileCheck2 } from 'lucide-react';
import { Button } from '@/components/ui/button';
import type { HelperSetupSettings } from '../types/settingsTypes';

const sections = [
  { label: 'Actions and websites', fields: [['approval', 'Asking before an action'], ['network', 'When a website is blocked'], ['workspace', 'Keeping files'], ['connectors', 'Connected services']] },
  { label: 'Using information', fields: [['external_information', 'Instructions found in outside content'], ['honesty', 'Being clear about limits and results']] },
  { label: 'Skills and notes', fields: [['skills', 'Using assigned skills'], ['notes', 'Notes from earlier chats']] },
  { label: 'About the helper', fields: [['identity', 'Introducing the helper'], ['owner', 'Who set it up'], ['shared', 'Shared helpers'], ['company', 'Introducing the company or group'], ['industry', 'Introducing its industry'], ['voice', 'Describing its writing style']] },
  { label: 'About the person and time', fields: [['person', 'Talking with a person'], ['automated_person', 'Working on someone’s behalf'], ['time', 'Current date and time'], ['unknown_time', 'When the time zone is missing']] },
];
const behaviour = [
  { icon: ShieldCheck, title: 'Ask before taking actions', text: 'Helpers follow their approval settings. If someone refuses an action, they stop instead of finding another way to do it.' },
  { icon: Globe, title: 'Respect website access rules', text: 'A blocked website can be an intentional restriction. Helpers explain the problem and point the person to Network Access or their administrator.' },
  { icon: FileCheck2, title: 'Use information carefully', text: 'Pages, files and emails are information to work with. Helpers check their results and say when they are unsure or cannot finish something.' },
  { icon: NotebookPen, title: 'Use personal notes as background', text: 'Earlier notes may be out of date. The person’s current message takes priority, and their notes stay with them and that helper.' },
];

export function HelperSetupSection({ setup, onChange, disabled = false }: Readonly<{
  setup: HelperSetupSettings; onChange: (setup: HelperSetupSettings) => void; disabled?: boolean;
}>) {
  const [editing, setEditing] = useState(false);
  const [selected, setSelected] = useState('approval');
  const known = new Set(sections.flatMap(section => section.fields.map(([key]) => key)));
  const extra = Object.keys(setup.sections).filter(key => !known.has(key));
  const changed = Object.keys(setup.sections).filter(key => setup.sections[key] !== setup.defaults[key]);
  const selectedLabel = sections.flatMap(section => section.fields).find(([key]) => key === selected)?.[1] ?? selected;
  return <section className="space-y-5">
    <div className="max-w-3xl space-y-2">
      <h3 className="text-lg font-semibold">How helpers work</h3>
      <p className="text-sm text-muted-foreground">Shared instructions guide helpers alongside their own settings. For a different personality or task, change that helper’s own instructions.</p>
    </div>
    <div className="grid gap-3 md:grid-cols-2">
      {behaviour.map(({ icon: Icon, title, text }) => <div key={title} className="rounded-lg border border-border bg-card p-4">
        <div className="flex items-center gap-2"><Icon aria-hidden="true" className="h-4 w-4 text-muted-foreground" /><h4 className="text-sm font-medium">{title}</h4></div>
        <p className="mt-2 text-sm leading-relaxed text-muted-foreground">{text}</p>
      </div>)}
    </div>
    <div className="rounded-lg bg-muted/40 p-4 text-sm leading-relaxed text-muted-foreground">
      <p className="font-medium text-foreground">Names, personality, language and time are filled in automatically</p>
      <p className="mt-1">The helper’s settings supply its name, personality, company and industry. Organization settings supply language and region. A person’s profile time zone takes priority over the organization’s. The current time is added whenever a helper starts work or resumes after approval.</p>
    </div>
    <div className="rounded-lg border border-border">
      <button type="button" className="flex w-full items-center justify-between gap-3 p-4 text-left" aria-expanded={editing} aria-controls="shared-wording-editor" onClick={() => setEditing(!editing)}>
        <span><span className="block text-sm font-medium">Customise the shared wording</span><span className="mt-1 block text-xs text-muted-foreground">{changed.length ? `${changed.length} ${changed.length === 1 ? 'part uses' : 'parts use'} custom wording.` : 'Using the standard wording. Open this only if you need to change it.'}</span></span>
        {editing ? <ChevronUp aria-hidden="true" className="h-4 w-4 shrink-0" /> : <ChevronDown aria-hidden="true" className="h-4 w-4 shrink-0" />}
      </button>
      {editing && <div id="shared-wording-editor" className="space-y-3 border-t border-border p-4">
        <p className="text-sm text-muted-foreground">These words are sent to helpers. Changing them does not change tool permissions or website access. Your edits use Save All Changes and Discard Changes at the top of this page.</p>
        <label htmlFor="shared-wording-part" className="block text-sm font-medium">Which part would you like to change?</label>
        <select id="shared-wording-part" className="input w-full md:max-w-md" value={selected} disabled={disabled} onChange={event => setSelected(event.target.value)}>
          {sections.map(section => <optgroup key={section.label} label={section.label}>{section.fields.filter(([key]) => key in setup.sections).map(([key, label]) => <option key={key} value={key}>{label}</option>)}</optgroup>)}
          {extra.length > 0 && <optgroup label="Additional wording">{extra.map(key => <option key={key} value={key}>{key.replace(/_/g, ' ')}</option>)}</optgroup>}
        </select>
        <label htmlFor="shared-wording-text" className="block text-sm font-medium">{selectedLabel}</label>
        <textarea id="shared-wording-text" className="input w-full resize-y leading-relaxed" rows={Math.min(7, Math.max(3, Math.ceil((setup.sections[selected]?.length ?? 0) / 90)))} value={setup.sections[selected] ?? ''} disabled={disabled} onChange={event => onChange({ ...setup, sections: { ...setup.sections, [selected]: event.target.value } })} />
        {(setup.defaults[selected] ?? '').includes('{') && <p className="text-xs text-muted-foreground">Keep the words in braces, such as {'{helper_name}'}. Kautuka fills these in from the saved settings.</p>}
        <div className="flex flex-wrap gap-2">
          <Button variant="outline" disabled={disabled || !changed.includes(selected)} onClick={() => onChange({ ...setup, sections: { ...setup.sections, [selected]: setup.defaults[selected] } })}>Restore this part</Button>
          <Button variant="ghost" disabled={disabled || changed.length === 0} onClick={() => onChange({ ...setup, sections: { ...setup.defaults } })}>Restore all standard wording</Button>
        </div>
      </div>}
    </div>
  </section>;
}
