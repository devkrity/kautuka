import { useEffect, useState } from 'react';
import { apiClient } from '@/lib/apiClient';
import { Button } from '@/components/ui/button';
import { RegionalPicker } from '@/features/settings';
import { apiError } from '@/features/settings';

export function PersonalTimeZoneSection() {
  const [zone, setZone] = useState('');
  const [message, setMessage] = useState('');
  const [saving, setSaving] = useState(false);
  useEffect(() => { apiClient.get<{ timeZone: string }>('/auth/me/time-zone').then(response => setZone(response.data.timeZone)).catch(error => setMessage(apiError(error))); }, []);
  async function save() {
    setSaving(true);
    try { const response = await apiClient.put<{ timeZone: string }>('/auth/me/time-zone', { timeZone: zone }); setZone(response.data.timeZone); setMessage('Time zone saved.'); }
    catch (error) { setMessage(apiError(error)); }
    finally { setSaving(false); }
  }
  return <section className="workspace-block space-y-3">
    <RegionalPicker label="Your time zone" kind="zones" value={zone} onChange={setZone} allowDefault />
    <p className="text-xs text-muted-foreground">Choose ‘Use organization time zone’ to follow the shared setting. Your choice affects only your chats and the default for your new Autopilot schedules.</p>
    {message && <p role="status" className="text-sm">{message}</p>}
    <Button disabled={saving} onClick={() => void save()}>Save time zone</Button>
  </section>;
}
