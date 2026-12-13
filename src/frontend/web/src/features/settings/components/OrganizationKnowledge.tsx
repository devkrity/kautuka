import React, { useEffect, useState } from 'react';
import { isAxiosError } from 'axios';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Textarea } from '@/components/ui/textarea';
import { OrganizationDocuments } from './OrganizationDocuments';
import {
  contentLimit,
  organizationKnowledge,
  titleLimit,
  type OrganizationFact,
} from '../api/organizationKnowledge';

type Draft =
  | { action: 'save'; original?: OrganizationFact; title: string; content: string }
  | { action: 'delete'; original: OrganizationFact };

export default function OrganizationKnowledge() {
  const [facts, setFacts] = useState<OrganizationFact[]>();
  const [draft, setDraft] = useState<Draft>();
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<'load' | 'stale' | 'save'>();
  const [reload, setReload] = useState(0);

  useEffect(() => {
    let active = true;
    organizationKnowledge.list().then(
      (items) => {
        if (active) setFacts(items);
      },
      () => {
        if (active) setError('load');
      }
    );
    return () => {
      active = false;
    };
  }, [reload]);

  function reset(refresh: boolean) {
    setDraft(undefined);
    setError(undefined);
    if (refresh) {
      setFacts(undefined);
      setReload((value) => value + 1);
    }
  }

  const valid =
    draft &&
    (draft.action === 'delete' ||
      (draft.title.trim() &&
        draft.content.trim() &&
        draft.title.length <= titleLimit &&
        draft.content.length <= contentLimit &&
        (draft.title.trim() !== draft.original?.title ||
          draft.content.trim() !== draft.original?.content)));

  async function submit(event: React.FormEvent) {
    event.preventDefault();
    if (!draft || !facts || !valid || saving || error === 'stale') return;
    setSaving(true);
    setError(undefined);
    try {
      const others = facts.filter((fact) => fact.id !== draft.original?.id);
      if (draft.action === 'delete') {
        await organizationKnowledge.remove(draft.original);
        setFacts(others);
      } else {
        const saved = await organizationKnowledge.save(
          {
            title: draft.title.trim(),
            content: draft.content.trim(),
          },
          draft.original
        );
        setFacts([saved, ...others]);
      }
      reset(false);
    } catch (cause) {
      setError(isAxiosError(cause) && cause.response?.status === 409 ? 'stale' : 'save');
    } finally {
      setSaving(false);
    }
  }

  const editor = draft && (
    <form className="space-y-3 rounded-lg border p-3" onSubmit={submit}>
      {draft.action === 'delete' ? (
        <p className="break-words text-sm">
          Delete “{draft.original.title}” for everyone? Earlier replies will stay as they are.
        </p>
      ) : (
        <>
          <div>
            <label className="mb-1 block text-sm font-medium" htmlFor="fact-title">
              Title
            </label>
            <Input
              id="fact-title"
              required
              maxLength={titleLimit}
              value={draft.title}
              disabled={saving}
              placeholder="Office opening hours"
              onChange={(e) => setDraft({ ...draft, title: e.target.value })}
            />
          </div>
          <div>
            <label className="mb-1 block text-sm font-medium" htmlFor="fact-details">
              Details
            </label>
            <Textarea
              id="fact-details"
              required
              maxLength={contentLimit}
              value={draft.content}
              disabled={saving}
              aria-describedby="fact-length"
              onChange={(e) => setDraft({ ...draft, content: e.target.value })}
            />
            <p id="fact-length" className="mt-1 text-xs text-muted-foreground">
              {draft.content.length} of {contentLimit} characters
            </p>
          </div>
        </>
      )}
      {error === 'save' && <p role="alert">Couldn’t save this change. Please try again.</p>}
      {error === 'stale' ? (
        <>
          <p role="alert">
            This fact changed or was deleted. Reload to see the latest facts. Any unsaved edits here
            will be lost.
          </p>
          <Button type="button" variant="secondary" onClick={() => reset(true)}>
            Reload facts
          </Button>
        </>
      ) : (
        <div className="flex flex-wrap gap-2">
          <Button
            type="submit"
            disabled={saving || !valid}
            variant={draft.action === 'delete' ? 'destructive' : 'default'}
          >
            {saving
              ? 'Saving…'
              : draft.action === 'delete'
                ? 'Confirm delete'
                : draft.original
                  ? 'Save changes'
                  : 'Publish'}
          </Button>
          <Button type="button" variant="outline" disabled={saving} onClick={() => reset(false)}>
            Cancel
          </Button>
        </div>
      )}
    </form>
  );

  return (
    <section className="workspace-block space-y-3" aria-labelledby="organization-knowledge">
      <h3 id="organization-knowledge" className="text-base font-semibold">
        Organization knowledge
      </h3>
      <OrganizationDocuments />
      <h4 className="border-t pt-3 text-sm font-semibold">Facts</h4>
      <p className="text-sm text-muted-foreground">
        Anyone signed in can get these facts in a private chat with history turned on.
        Relevant details may be sent to the helper’s model provider. Leave out passwords
        and private details.
      </p>
      {error === 'load' ? (
        <>
          <p role="alert">Couldn’t load organization facts.</p>
          <Button variant="outline" onClick={() => reset(true)}>
            Try again
          </Button>
        </>
      ) : !facts ? (
        <p role="status">Loading facts…</p>
      ) : (
        <>
          {!draft && (
            <Button onClick={() => setDraft({ action: 'save', title: '', content: '' })}>
              Add fact
            </Button>
          )}
          {!draft?.original && editor}
          {facts.map((fact) => (
            <article key={fact.id} className="space-y-2 border-t pt-3">
              {draft?.original?.id === fact.id ? (
                editor
              ) : (
                <>
                  <h5 className="break-words text-sm font-semibold">{fact.title}</h5>
                  <p className="whitespace-pre-wrap break-words text-sm">{fact.content}</p>
                  {!draft && (
                    <div className="flex gap-2">
                      <Button
                        size="sm"
                        variant="outline"
                        aria-label={`Edit ${fact.title}`}
                        onClick={() =>
                          setDraft({
                            action: 'save',
                            original: fact,
                            title: fact.title,
                            content: fact.content,
                          })
                        }
                      >
                        Edit
                      </Button>
                      <Button
                        size="sm"
                        variant="ghost"
                        aria-label={`Delete ${fact.title}`}
                        onClick={() => setDraft({ action: 'delete', original: fact })}
                      >
                        Delete
                      </Button>
                    </div>
                  )}
                </>
              )}
            </article>
          ))}
        </>
      )}
    </section>
  );
}
