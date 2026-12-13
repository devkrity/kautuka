import { useEffect, useId, useState } from 'react';
import { isAxiosError } from 'axios';
import { Button } from '@/components/ui/button';
import { Checkbox } from '@/components/ui/checkbox';
import { getMemoryPreferences, setMemoryPreferences } from '../api/memories';
import type { MemoryPreferences } from '../schemas/memorySchema';

const options = [
  {
    key: 'usePersonal',
    label: 'Use my personal memories',
    detail: 'Use notes you keep for yourself, even after you delete the helper that saved them.',
  },
  {
    key: 'share',
    label: 'Share memories with other helpers',
    detail: 'Helpers you allow can use all current and future notes this helper saves for you. Chats are shared separately.',
  },
  {
    key: 'consume',
    label: 'Use memories from other helpers',
    detail: 'Use shared notes and messages from chats you’ve chosen to share.',
  },
] as const;

type Props = { agentId: string; name: string };

export function HelperMemoryPreferences({ agentId, name }: Props) {
  if (!agentId) return null;
  // A newly selected helper must never inherit pending requests or settings from the previous one.
  return <SavedHelperPreferences key={agentId} agentId={agentId} name={name} />;
}

function SavedHelperPreferences({ agentId, name }: Props) {
  const prefix = useId();
  const [preferences, setPreferences] = useState<MemoryPreferences | null>(null);
  const [saving, setSaving] = useState(false);
  const [notice, setNotice] = useState('');
  const [error, setError] = useState('');

  async function load() {
    setPreferences(null);
    setError('');
    setNotice('');
    try {
      setPreferences(await getMemoryPreferences(agentId));
    } catch {
      setError('Couldn’t load your memory settings.');
    }
  }

  useEffect(() => { void load(); }, [agentId]);

  async function change(key: keyof MemoryPreferences, checked: boolean) {
    if (!preferences || saving) return;
    const next = { ...preferences, [key]: checked };
    setSaving(true);
    setError('');
    setNotice('');
    try {
      await setMemoryPreferences(agentId, preferences, next);
      setPreferences(next);
      setNotice('Changes saved.');
    } catch (e) {
      if (isAxiosError(e) && e.response?.status === 412) {
        await load();
        setNotice('Your settings changed elsewhere. Check the latest choices before trying again.');
      } else {
        setError('Couldn’t confirm your change. Reload to check what was saved.');
      }
    } finally {
      setSaving(false);
    }
  }

  return (
    <section className="settings-subpanel space-y-3">
      <div>
        <h3 className="text-base font-semibold">Memory settings for {name}</h3>
        <p className="text-sm text-muted-foreground">
          These choices apply only to your private chats. Changes save automatically.
        </p>
      </div>
      {preferences && (
        <div className="space-y-3">
          {options.map(({ key, label, detail }) => (
            <label key={key} className="flex items-start gap-2 text-sm">
              <Checkbox
                className="mt-0.5 shrink-0"
                aria-label={label}
                aria-describedby={`${prefix}-${key}`}
                checked={preferences[key]}
                disabled={saving || !!error}
                onChange={event => void change(key, event.target.checked)}
              />
              <span>
                <span className="block font-medium">{label}</span>
                <span id={`${prefix}-${key}`} className="block text-xs text-muted-foreground">{detail}</span>
              </span>
            </label>
          ))}
          <p className="text-xs text-muted-foreground">
            Requires chat history. Turning sharing off keeps earlier replies and personal copies.
          </p>
        </div>
      )}
      {error ? (
        <p role="alert" className="text-sm text-destructive">
          {error} <Button type="button" size="xs" variant="link" onClick={() => void load()}>Reload</Button>
        </p>
      ) : (saving || !preferences || notice) && (
        <p role="status" className="text-sm text-muted-foreground">
          {saving ? 'Saving…' : !preferences ? 'Loading your choices…' : notice}
        </p>
      )}
    </section>
  );
}
