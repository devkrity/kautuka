import type { AgentSettingsEntry, ModelEntry } from '../types/settingsTypes';
import { useEffect, useId, useState } from 'react';
import { settingsAdmin } from '../api/settingsAdmin';

export function ReasoningSelect({
  modelId,
  providerId,
  modelName,
  inherited,
  value,
  onChange,
}: {
  modelId?: string;
  providerId?: string;
  modelName?: string;
  inherited?: unknown;
  value?: string | null;
  onChange(level: string): void;
}) {
  const id = useId();
  const key = JSON.stringify([modelId, providerId, modelName]);
  const [result, setResult] = useState<{ key: string; levels: string[]; default: string | null }>();
  const ready = !!modelId || (!!providerId && !!modelName?.trim());
  useEffect(() => {
    if (!ready) return;
    let active = true;
    const timer = setTimeout(async () => {
      try {
        const { data } = await settingsAdmin.reasoning(
          modelId ? { modelId } : { providerId, modelName }
        );
        if (active && Array.isArray(data?.levels)) setResult({ ...data, key });
      } catch {
        if (active) setResult({ key, levels: [], default: null });
      }
    }, 300);
    return () => {
      active = false;
      clearTimeout(timer);
    };
  }, [key, modelId, modelName, providerId, ready]);
  const current = result?.key === key ? result : undefined;
  if (!ready || (!current?.levels.length && !value)) return null;
  const fallback = (modelId && typeof inherited === 'string' && inherited) || current?.default;
  const label = (s: string) =>
    s === 'xhigh' ? 'Extra high' : s.charAt(0).toUpperCase() + s.slice(1);
  return (
    <div className="mt-2">
      <label htmlFor={id} className="mb-1 block text-sm font-medium">
        Reasoning
      </label>
      <select
        id={id}
        className="input w-full"
        value={value || ''}
        onChange={(e) => onChange(e.target.value)}
      >
        <option value="">
          {modelId ? 'Inherit from model' : 'Provider default'}
          {fallback ? ' (' + label(fallback) + ')' : ''}
        </option>
        {value && !current?.levels.includes(value) && (
          <option value={value}>{label(value)} (saved)</option>
        )}
        {current?.levels.map((level) => (
          <option key={level} value={level}>
            {label(level)}
          </option>
        ))}
      </select>
    </div>
  );
}

export function AgentReasoningSelect({
  model,
  agent,
  onPatch,
}: {
  model?: ModelEntry;
  agent: AgentSettingsEntry;
  onPatch: (updater: (prev: AgentSettingsEntry) => AgentSettingsEntry) => void;
}) {
  return (
    <ReasoningSelect
      modelId={model?.id}
      value={agent.runtime?.reasoning}
      inherited={
        model?.settings?.reasoning ??
        (model?.settings?.disableThinking === true ? 'off' : undefined)
      }
      onChange={(reasoning) =>
        onPatch((prev) => ({ ...prev, runtime: { ...prev.runtime, reasoning: reasoning || null } }))
      }
    />
  );
}
