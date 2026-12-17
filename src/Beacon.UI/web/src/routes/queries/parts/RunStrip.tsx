import { cn } from '@/lib/utils';

/** How one stored run went, as the queries list sends it: `ok`, `warn` (skipped) or `crit` (failed or timed out). */
export type RunOutcome = 'ok' | 'warn' | 'crit';

/** The strip always has this many slots, so strips of queries with fewer runs line up. */
export const RUN_STRIP_SLOTS = 12;

const FILL: Record<RunOutcome, string> = {
  ok: 'bg-ok-fill',
  warn: 'bg-warn-fill',
  crit: 'bg-crit-fill',
};

const COUNTED: Record<RunOutcome, string> = {
  ok: 'succeeded',
  warn: 'skipped',
  crit: 'failed',
};

const NEWEST: Record<RunOutcome, string> = {
  ok: 'succeeded',
  warn: 'was skipped',
  crit: 'failed',
};

function isOutcome(value: string): value is RunOutcome {
  return value === 'ok' || value === 'warn' || value === 'crit';
}

/** The newest runs the strip can draw, oldest first; values the strip does not know are left out. */
export function runOutcomes(runs: readonly string[] | null | undefined): RunOutcome[] {
  return (runs ?? []).filter(isOutcome).slice(-RUN_STRIP_SLOTS);
}

/** The runs in words: "Last 12 runs: 10 succeeded, 1 skipped, 1 failed. Newest run failed." Empty when there are none. */
export function describeRuns(runs: readonly string[] | null | undefined): string {
  const outcomes = runOutcomes(runs);
  if (outcomes.length === 0) {
    return '';
  }

  const newest = outcomes[outcomes.length - 1];
  if (outcomes.length === 1) {
    return `Last run ${NEWEST[newest]}.`;
  }

  const counts = (['ok', 'warn', 'crit'] as const)
    .map(outcome => ({ outcome, count: outcomes.filter(x => x === outcome).length }))
    .filter(x => x.count > 0)
    .map(x => `${x.count} ${COUNTED[x.outcome]}`)
    .join(', ');
  return `Last ${outcomes.length} runs: ${counts}. Newest run ${NEWEST[newest]}.`;
}

interface RunStripProps {
  /** Outcomes of the newest runs, oldest first. */
  runs: readonly string[] | null | undefined;
  /** `sm` for a table cell, `lg` for a panel that has the width. */
  size?: 'sm' | 'lg';
  /** Hide the strip from assistive technology when the same words are on screen next to it. */
  decorative?: boolean;
  className?: string;
}

/**
 * How a query's newest runs went, one bar per run, oldest on the left and newest on the right. Fewer runs than slots
 * leave the leading slots empty, so strips line up. Screen readers hear it as one image described in words.
 */
export function RunStrip({ runs, size = 'sm', decorative = false, className }: RunStripProps) {
  const outcomes = runOutcomes(runs);
  if (outcomes.length === 0) {
    return <span className={cn('text-sm text-text-subtle', className)}>No runs yet</span>;
  }

  const bar = size === 'lg' ? 'h-[22px] rounded-[3px]' : 'h-4 w-1 rounded-[1.5px]';
  const a11y = decorative ? { 'aria-hidden': true } : { role: 'img', 'aria-label': describeRuns(outcomes) };
  return (
    <span
      {...a11y}
      className={cn(
        size === 'lg' ? 'grid grid-cols-12 gap-[3px]' : 'inline-grid grid-cols-[repeat(12,4px)] gap-[2px] align-middle',
        className,
      )}
    >
      {Array.from({ length: RUN_STRIP_SLOTS - outcomes.length }, (_, index) => (
        <span key={`empty-${index}`} data-outcome="none" className={cn(bar, 'bg-surface-sunk')} />
      ))}
      {outcomes.map((outcome, index) => (
        <span key={index} data-outcome={outcome} className={cn(bar, FILL[outcome])} />
      ))}
    </span>
  );
}
