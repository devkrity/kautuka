import { useEffect, useState } from 'react';
import { Select } from '@/components/ui/select';
import { settingsAdmin } from '../api/settingsAdmin';
import type { ModelEntry, AdvancedSettingsEntry } from '../types/settingsTypes';

export default function MemorySearchSection({ enabled, modelId, saving, onSelect, documentConsent, savedDocumentConsent, onDocumentConsent }: {
  enabled: boolean;
  modelId: string;
  saving: boolean;
  onSelect: (id: string) => void;
  documentConsent: string;
  savedDocumentConsent: string;
  onDocumentConsent: (value: string) => void;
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

  const offer = enabled && memory?.embeddingModelId === modelId ? memory.organizationEmbeddingOffer : null;
  const documentStatus = memory?.organizationEmbeddingStatus;
  const liveConsent = documentStatus && documentStatus !== 'off' ? offer : '';
  const changedElsewhere = Boolean(offer && !saving && (
    savedDocumentConsent !== liveConsent || (documentConsent && documentConsent !== offer)
  ));
  const consented = changedElsewhere ? Boolean(liveConsent) : documentConsent === offer;
  const information = changedElsewhere
    ? `Policy access changed elsewhere and is now ${consented ? 'on' : 'off'}. Reload settings before changing it.`
    : consented !== Boolean(liveConsent)
    ? 'Save changes to apply your choice.'
    : !consented ? 'Policy documents use word search only.'
    : documentStatus === 'ready' ? 'Policy documents are ready to search by meaning.'
    : documentStatus === 'unavailable' ? 'Model unavailable. Word search still works.'
    : documentStatus === 'too-large' ? 'More than 4,096 policy sections. Word search still works.'
    : 'Preparing policy documents. Word search still works.';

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
      <p className="text-sm text-muted-foreground">Helpers search the words in your notes first. Choose a model to also find related notes when word search finds nothing. For organization policies, save embeddinggemma:300m on Ollama first, then review access below.</p>
      <Select id="embedding-model" value={enabled ? modelId : ''} onChange={event => onSelect(event.target.value)}>
        <option value="">Off (word search only)</option>
        {models.map(model => <option key={model.id} value={model.id}>{model.modelName}</option>)}
      </Select>
      <p className="text-xs text-muted-foreground" role="status">{status}</p>
      {offer && memory?.organizationEmbeddingDestination && !loadError && (
        <div className="space-y-2 border-t border-border pt-3">
          <label className="flex items-center gap-2 text-sm font-medium">
            <input type="checkbox" checked={consented} disabled={saving || changedElsewhere}
              aria-describedby="document-consent-description document-consent-status"
              onChange={event => onDocumentConsent(event.target.checked ? offer : '')} />
            Also search organization policies by meaning
          </label>
          <p id="document-consent-description" className="text-sm text-muted-foreground">
            Sends published policy text and search questions to the selected model at <strong>{memory.organizationEmbeddingDestination}</strong>.
            Helpers can use the model to find related passages when word search finds nothing.
          </p>
          <p id="document-consent-status" className="text-xs text-muted-foreground" role="status">{information}</p>
        </div>
      )}
      {enabled && modelId && memory?.embeddingModelId === modelId && !offer && !loadError && (
        <p className="text-xs text-muted-foreground">Policy documents use word search. Search by meaning is available with embeddinggemma:300m on Ollama.</p>
      )}
    </div>
  );
}
