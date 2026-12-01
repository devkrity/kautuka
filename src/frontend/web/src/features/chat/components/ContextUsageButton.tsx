import { Button } from '@/components/ui/button';
import { LoaderCircle, Pause } from 'lucide-react';
import { useId, useState } from 'react';
import type { SessionContextUsage } from '../api/sessions';

interface ContextUsageButtonProps {
  usage?: SessionContextUsage;
  compacting: boolean;
  disabled: boolean;
  onCompact: () => void;
}

export function ContextUsageButton({ usage, compacting, disabled, onCompact }: ContextUsageButtonProps) {
  const tooltipId = useId();
  const [dismissed, setDismissed] = useState(false);
  const paused = usage?.autoSuspended === true;
  const used = usage?.estimatedTokens;
  const capacity = usage?.windowTokens;
  const threshold = usage?.thresholdPercent;
  const percentage = used != null && capacity != null ? (used / capacity) * 100 : null;
  const fill = Math.min(percentage ?? 0, 100);
  const overThreshold = percentage != null && threshold != null && percentage >= threshold;

  return (
    <div className="group relative shrink-0" onPointerLeave={() => setDismissed(false)} onBlur={() => setDismissed(false)}>
      <Button
        type="button"
        size="icon"
        variant="ghost"
        aria-label="Compact conversation"
        aria-describedby={tooltipId}
        aria-busy={compacting}
        disabled={disabled || compacting}
        onClick={onCompact}
        onKeyDown={(event) => {
          if (event.key === 'Escape') setDismissed(true);
        }}
      >
        {compacting ? <LoaderCircle aria-hidden="true" className="size-4 animate-spin" /> : (
          <span
            aria-hidden="true"
            className={`grid size-5 place-items-center rounded-full ${paused || overThreshold ? 'text-amber-600 dark:text-amber-400' : 'text-primary'}`}
            style={{ background: `conic-gradient(currentColor ${fill}%, hsl(var(--muted-foreground) / 0.35) 0)` }}
          >
            <span className="grid size-[14px] place-items-center rounded-full bg-background">
              {paused && <Pause aria-hidden="true" className="size-2" />}
            </span>
          </span>
        )}
      </Button>
      <div
        id={tooltipId}
        role="tooltip"
        className={`pointer-events-none absolute right-0 bottom-full z-50 w-max max-w-60 pb-1 opacity-0 ${dismissed ? '' : 'group-hover:pointer-events-auto group-hover:opacity-100 group-focus-within:pointer-events-auto group-focus-within:opacity-100'}`}
      >
        <div className="rounded-md border bg-popover px-3 py-2 text-xs text-popover-foreground shadow-md">
          {percentage == null ? <p className="font-medium">Context estimate unavailable</p> : (
            <>
              <p className="font-medium">{Math.round(percentage).toLocaleString()}% of context used</p>
              <p>About {used?.toLocaleString()} of {capacity?.toLocaleString()} tokens</p>
            </>
          )}
          {threshold != null && <p>Automatic compaction at {threshold}%</p>}
          {paused && <p className="mt-1 font-medium">Automatic compaction paused</p>}
          <p className="mt-1 text-muted-foreground">
            {compacting ? 'Compacting…' : paused ? 'Click to compact and resume, or use /compact' : 'Click to compact now'}
          </p>
        </div>
      </div>
    </div>
  );
}
