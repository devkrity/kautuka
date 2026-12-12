import { isAxiosError } from 'axios';
import { useEffect, useRef, useState } from 'react';
import { toast } from 'sonner';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { organizationDocuments, type OrganizationDocument } from '../api/organizationDocuments';

const messages: Record<number, string> = {
  409: 'This document changed or was withdrawn. Reload the list and review it before trying again.',
  413: 'This file or its extracted text is too large. Choose a smaller file up to 2 MiB.',
  415: 'Choose a TXT, MD, DOCX or PDF file.',
  422: 'Kautuka couldn’t read this file. Choose a document with selectable text or save it as UTF-8 text.',
  503: 'Check that document ingestion is enabled in Settings → Advanced and the reader is available, or upload a UTF-8 TXT or MD file.',
};

function fileProblem(file?: File) {
  if (!file) return;
  if (file.name.trim().length > 160) return 'Shorten the file name to 160 characters or fewer.';
  if (!/\.(txt|md|docx|pdf)$/i.test(file.name)) return messages[415];
  if (file.size > 2 * 1024 * 1024) return messages[413];
  if (!file.size) return 'This file is empty. Choose a document with text.';
}

type Action = { kind: 'replace' | 'withdraw'; original: OrganizationDocument };

export function OrganizationDocuments() {
  const [documents, setDocuments] = useState<OrganizationDocument[]>();
  const [loadFailed, setLoadFailed] = useState(false);
  const [reload, setReload] = useState(0);
  const [action, setAction] = useState<Action>();
  const [file, setFile] = useState<File>();
  const [failure, setFailure] = useState<number>();
  const [saving, setSaving] = useState(false);
  const input = useRef<HTMLInputElement>(null);

  useEffect(() => {
    let active = true;
    organizationDocuments.list().then(
      (items) => {
        if (active) setDocuments(items);
      },
      () => {
        if (active) setLoadFailed(true);
      }
    );
    return () => {
      active = false;
    };
  }, [reload]);

  function cancel() {
    setAction(undefined);
    setFile(undefined);
    setFailure(undefined);
    if (input.current) input.current.value = '';
  }

  function refresh() {
    cancel();
    setDocuments(undefined);
    setLoadFailed(false);
    setReload((value) => value + 1);
  }

  const problem = fileProblem(file);
  const withdrawing = action?.kind === 'withdraw';
  const stale = failure === 409;

  async function save() {
    if (!documents || saving || stale || problem) return;
    setFailure(undefined);
    setSaving(true);
    try {
      const others = documents.filter((item) => item.id !== action?.original.id);
      if (withdrawing) {
        await organizationDocuments.withdraw(action.original);
        setDocuments(others);
        toast.success('Policy document withdrawn.');
      } else if (file) {
        const published = await organizationDocuments.publish(file, action?.original);
        setDocuments([published, ...others]);
        toast.success(action ? 'Policy document replaced.' : 'Policy document published.');
      }
      cancel();
    } catch (error) {
      setFailure(isAxiosError(error) ? (error.response?.status ?? 0) : 0);
    } finally {
      setSaving(false);
    }
  }

  const editor = (
    <div className="space-y-2 text-sm">
      {withdrawing ? (
        <p className="break-words">
          Withdraw “{action.original.fileName}” for everyone? Helpers will no longer look it up.
          Earlier replies will stay as they are.
        </p>
      ) : (
        <>
          <label htmlFor="policy-file" className="block break-words font-medium">
            {action ? `Replacement for “${action.original.fileName}”` : 'New policy file'}
          </label>
          <Input
            id="policy-file"
            ref={input}
            type="file"
            accept=".txt,.md,.docx,.pdf"
            aria-describedby="policy-formats"
            disabled={saving || stale}
            onChange={(event) => {
              setFile(event.target.files?.[0]);
              setFailure(undefined);
            }}
          />
          <p id="policy-formats" className="text-xs text-muted-foreground">
            TXT or MD in UTF-8, DOCX or PDF. Up to 2 MiB per file.
          </p>
        </>
      )}
      {problem && <p role="alert">{problem}</p>}
      {failure !== undefined && (
        <p role="alert">
          {messages[failure] ??
            'Couldn’t confirm this change. Check the document list before trying again.'}
        </p>
      )}
      <div className="flex flex-wrap gap-2">
        {!stale && (
          <Button
            variant={withdrawing ? 'destructive' : 'default'}
            disabled={saving || (!withdrawing && (!file || !!problem))}
            onClick={save}
          >
            {saving
              ? 'Saving…'
              : withdrawing
                ? 'Confirm withdrawal'
                : action
                  ? 'Replace document'
                  : 'Publish document'}
          </Button>
        )}
        {failure !== undefined && (
          <Button variant="outline" onClick={refresh}>
            Reload documents
          </Button>
        )}
        {!stale && (action || file) && (
          <Button variant="outline" disabled={saving} onClick={cancel}>
            Cancel
          </Button>
        )}
      </div>
    </div>
  );

  return (
    <section className="space-y-3" aria-labelledby="organization-policies">
      <h4 id="organization-policies" className="text-sm font-semibold">
        Policy documents
      </h4>
      <p className="text-sm text-muted-foreground">
        Anyone signed in can get answers from these documents in private chats with history turned
        on. Relevant text may go to the helper’s model provider. Only publish information everyone
        can see. Kautuka keeps the file name and extracted text and discards the original file.
      </p>
      {loadFailed ? (
        <>
          <p role="alert">Couldn’t load policy documents.</p>
          <Button variant="outline" onClick={refresh}>
            Reload documents
          </Button>
        </>
      ) : !documents ? (
        <p role="status">Loading documents…</p>
      ) : (
        <>
          {!action && editor}
          {documents.map((item) => (
            <article key={item.id} className="space-y-2 border-t pt-3">
              <h5 className="break-words text-sm font-semibold">{item.fileName}</h5>
              <p className="text-xs text-muted-foreground">
                {item.sectionCount} {item.sectionCount === 1 ? 'section' : 'sections'}
              </p>
              {action?.original.id === item.id && editor}
              {!file && !action && (
                <div className="flex flex-wrap gap-2">
                  <Button
                    size="sm"
                    variant="outline"
                    aria-label={`Replace ${item.fileName}`}
                    onClick={() => setAction({ kind: 'replace', original: item })}
                  >
                    Replace
                  </Button>
                  <Button
                    size="sm"
                    variant="ghost"
                    aria-label={`Withdraw ${item.fileName}`}
                    onClick={() => setAction({ kind: 'withdraw', original: item })}
                  >
                    Withdraw
                  </Button>
                </div>
              )}
            </article>
          ))}
        </>
      )}
    </section>
  );
}
