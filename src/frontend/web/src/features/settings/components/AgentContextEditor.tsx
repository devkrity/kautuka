import { Input } from '@/components/ui/input';
import type { AgentSettingsEntry, PersonaDefinitions } from '../types/settingsTypes';

export interface AgentContextEditorProps {
  agent: AgentSettingsEntry;
  definitions: PersonaDefinitions;
  onPatch: (updater: (previous: AgentSettingsEntry) => AgentSettingsEntry) => void;
}

export function AgentContextEditor({ agent, definitions, onPatch }: Readonly<AgentContextEditorProps>) {
  return (
      <div className="settings-subpanel-compact space-y-3">
        <label className="block text-sm" htmlFor={`agent-category-${agent.id}`}>Category</label><p className="text-xs text-muted-foreground">A label for organising helpers. It does not change what this helper can do.</p>
        <select id={`agent-category-${agent.id}`} className="input" value={agent.persona.category ?? 'general'} onChange={event => onPatch(previous => ({ ...previous, persona: { ...previous.persona, category: event.target.value } }))}>
          {[...new Set([...(definitions.categories ?? ['general']), agent.persona.category ?? 'general'])].map(category => <option key={category} value={category}>{category.charAt(0).toUpperCase() + category.slice(1)}</option>)}
        </select>
        {(['companyName', 'industry'] as const).map(key => <div key={key}>
          <label className="block text-sm" htmlFor={`agent-${key}-${agent.id}`}>{key === 'companyName' ? 'Company name' : 'Industry'}</label>
          <Input id={`agent-${key}-${agent.id}`} value={agent.persona[key] ?? ''} placeholder="Use organization default" onChange={event => onPatch(previous => ({ ...previous, persona: { ...previous.persona, [key]: event.target.value || null } }))} />
        </div>)}
      </div>
  );
}
