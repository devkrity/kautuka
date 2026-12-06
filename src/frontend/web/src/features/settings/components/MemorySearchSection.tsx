import { useEffect, useState } from 'react';
import { Select } from '@/components/ui/select';
import { settingsAdmin } from '../api/settingsAdmin';
import type { ModelEntry, AdvancedSettingsEntry } from '../types/settingsTypes';

export default function MemorySearchSection({ enabled, modelId, saving, onSelect }: {
  enabled: boolean;
  modelId: string;
  saving: boolean;
  onSelect: (id: string) => void;
}) {
  const [models, setModels] = useState<ModelEntry[]>([]);
  const [memory, setMemory] = useState<AdvancedSettingsEntry['memory']>();
  const [loadError, setLoadError] = useState(false);
  useEffect(() => {
    let active = true;
    void settingsAdmin.listModels().then(({ data }) => {
      if (active) setModels(data.models);
    }).catch(() => { if (active) setLoadError(true); });
    const refresh = () => settingsAdmin.getAdvancedSettings().then(({ data }) => {
      if (active) setMemory(data.memory);
    }).catch(() => { if (active) setLoadError(true); });
    void refresh();
    const timer = enabled ? window.setInterval(() => void refresh(), 5000) : undefined;
    return () => { active = false; window.clearInterval(timer); };
  }, [enabled, saving]);

  let status = 'Off. Helpers can still find notes by their words.';
  if (!enabled && memory?.embeddingsEnabled) status = 'Save changes to turn off search by meaning.';
  if (loadError) status = 'Could not load the latest settings. Reopen Memory to try again.';
  else if (!enabled && !models.length && memory) status = 'Word search is on. To add search by meaning, register an embedding model in Settings, then Models.';
  else if (enabled) {
    if (!modelId) status = 'Choose a registered model to turn on search by meaning.';
    else if (!memory?.embeddingsEnabled || memory.embeddingModelId !== modelId) status = 'Save changes to prepare your notes.';
    else if (memory.embeddingStatus === 'ready') status = 'Ready to search related notes.';
    else if (memory.embeddingStatus === 'unavailable') status = 'Model unavailable. Word search still works.';
    else status = 'Preparing notes. Word search still works.';
  }

  return (
    <div className="space-y-2 rounded border border-border p-4">
      <label className="text-sm font-medium" htmlFor="embedding-model">Search notes by meaning</label>
      <p className="text-sm text-muted-foreground">Helpers search the words in your notes first. Choose a model to also find related notes when word search finds nothing.</p>
      <Select id="embedding-model" value={enabled ? modelId : ''} onChange={event => onSelect(event.target.value)}>
        <option value="">Off (word search only)</option>
        {models.map(model => <option key={model.id} value={model.id}>{model.modelName}</option>)}
      </Select>
      <p className="text-xs text-muted-foreground" role="status">{status}</p>
    </div>
  );
}
