import { RegionalPicker } from './RegionalPicker';
import React from 'react';
import { Building2 } from 'lucide-react';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { PageState } from '@/components/layout/PageState';
import { lazyImportWithRecovery } from '@/lib/lazyImportWithRecovery';
import { useOrganizationTab } from '../hooks/useOrganizationTab';

const OrganizationKnowledge = React.lazy(() =>
  lazyImportWithRecovery('settings:organization-knowledge', () => import('./OrganizationKnowledge'))
);

export function OrganizationTab() {
  const { draft, loading, saving, dirty, patch, save, error } = useOrganizationTab();

  if (loading) {
    return <PageState message="Loading organization settings…" />;
  }

  const handleSave = () => {
    save().catch((err) => console.error('Save organization failed:', err));
  };

  return (
    <div className="space-y-4">
      <div className="workspace-block">
        <div className="mb-4 flex items-start gap-3">
          <div className="rounded-lg bg-accent p-2 text-primary">
            <Building2 className="h-5 w-5" />
          </div>
          <div>
            <h3 className="text-base font-semibold">Organization</h3>
            <p className="mt-0.5 text-sm text-muted-foreground">
              Set your organization name and industry. These are used as defaults for all helper
              profiles — individual helpers can override them.
            </p>
          </div>
        </div>

        <div className="grid grid-cols-1 gap-4 md:grid-cols-2">
          <div>
            <label className="mb-1 block text-sm font-medium" htmlFor="org-name">
              Organization name
            </label>
            <Input
              id="org-name"
              placeholder="e.g. Acme Corp"
              value={draft.name ?? ''}
              onChange={(e) => patch({ name: e.target.value || null })}
            />
            <p className="mt-1 text-xs text-muted-foreground">
              Shared with helpers as their company name. Leave blank if not applicable.
            </p>
          </div>

          <div>
            <label className="mb-1 block text-sm font-medium" htmlFor="org-industry">
              Industry
            </label>
            <Input
              id="org-industry"
              placeholder="e.g. Software / Technology"
              value={draft.industry ?? ''}
              onChange={(e) => patch({ industry: e.target.value || null })}
            />
            <p className="mt-1 text-xs text-muted-foreground">
              Helps helpers tailor responses to your sector. Leave blank if not applicable.
            </p>
          </div>
        </div>

        <div className="mt-4 grid gap-4 md:grid-cols-2">
          <RegionalPicker label="Language and region" kind="languages" value={draft.locale ?? ''} onChange={locale => patch({ locale })} />
          <RegionalPicker label="Time zone" kind="zones" value={draft.timeZone ?? ''} onChange={timeZone => patch({ timeZone })} />
        </div>
        <Button variant="secondary" className="mt-3" onClick={() => patch({ locale: navigator.language, timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone })}>Use this browser's language and time zone</Button>
        <p className="mt-1 text-xs text-muted-foreground">Review these suggestions, then choose Save profile to confirm. Personal time zones take priority for each person's chats and new schedules.</p>
        {error && <p role="alert" className="text-sm text-destructive">{error}</p>}
        <div className="mt-4 flex items-center gap-3">
          <Button onClick={handleSave} disabled={saving || !dirty}>
            {saving ? 'Saving…' : 'Save profile'}
          </Button>
          {!dirty && !saving && (
            <span className="text-xs text-muted-foreground">No unsaved profile changes.</span>
          )}
        </div>
      </div>
      <React.Suspense fallback={<PageState message="Loading organization knowledge…" />}>
        <OrganizationKnowledge />
      </React.Suspense>
    </div>
  );
}
