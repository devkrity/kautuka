import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';

export function NotePresentationSection({ noteLength, noteCategories, onLengthChange, onCategoriesChange, onRestore, maximumNotes, tokenBudget, onMaximumChange, onBudgetChange }: Readonly<{
  maximumNotes: string; tokenBudget: string; onMaximumChange: (value: string) => void; onBudgetChange: (value: string) => void;
  noteLength: string; noteCategories: string; onLengthChange: (value: string) => void; onCategoriesChange: (value: string) => void; onRestore: () => void;
}>) {
  return <section className="rounded-lg border border-border p-4 space-y-3">
    <h3 className="font-medium">Notes from earlier chats</h3>
    <p className="max-w-3xl text-sm leading-relaxed text-muted-foreground">Helpers use a small selection of a person’s recent notes as background. The limits below control how much goes into a chat. All saved notes remain available to view, edit and delete in Memories.</p>
    <div className="max-w-xs space-y-1"><label htmlFor="max-injected-facts" className="block text-sm font-medium">Most notes included in each chat</label><Input id="max-injected-facts" type="number" min={1} value={maximumNotes} onChange={event => onMaximumChange(event.target.value)} /></div>
    <details className="text-sm">
      <summary className="cursor-pointer font-medium">Advanced note formatting</summary>
      <div className="mt-3 grid gap-4 md:grid-cols-2">
        <div><label htmlFor="injection-budget" className="block font-medium">Space for notes (tokens)</label><Input id="injection-budget" type="number" min={1} value={tokenBudget} onChange={event => onBudgetChange(event.target.value)} /><p className="mt-1 text-xs text-muted-foreground">A token is a small piece of text. A smaller budget leaves room for fewer notes.</p></div>
        <div><label htmlFor="note-length" className="block font-medium">Maximum characters in each note</label><Input id="note-length" type="number" min={1} value={noteLength} onChange={event => onLengthChange(event.target.value)} /><p className="mt-1 text-xs text-muted-foreground">Keeps the copy sent to the helper brief. Your saved note stays complete.</p></div>
        <div><label htmlFor="note-categories" className="block font-medium">Note categories</label><Input id="note-categories" value={noteCategories} onChange={event => onCategoriesChange(event.target.value)} /><p className="mt-1 text-xs text-muted-foreground">Labels for organising notes, separated by commas. Notes with another label use the first category here.</p></div>
      </div>
      <p className="mt-3 text-xs text-muted-foreground">A chat paused for approval keeps the notes it received before pausing. Changes are saved with Save All Changes.</p>
    </details>
    <Button variant="outline" onClick={onRestore}>Restore standard note settings</Button>
  </section>;
}
