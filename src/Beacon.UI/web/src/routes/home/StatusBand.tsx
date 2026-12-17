import { CircleCheck, CircleDashed, CircleX, CloudOff, TriangleAlert, type LucideIcon } from 'lucide-react';
import { Card, Skeleton } from '@/components/beacon';
import { cn } from '@/lib/utils';
import type { ExecutionUptimeTick } from './queries';

export type UptimeState = 'ok' | 'warn' | 'crit' | 'idle';

export interface UptimeSummary {
  /** How many hours the ticks cover. */
  hours: number;
  /** Hours in which a run failed or timed out. */
  failedHours: number;
  /** Hours in which a run was skipped (its owner may no longer run it). */
  skippedHours: number;
  /** The worst hour. */
  state: UptimeState;
  /** One sentence answering "is everything running?". */
  sentence: string;
  /** What the sentence leaves out: skipped hours beside failed ones. */
  detail: string | null;
}

/**
 * Reads the hourly run ticks (oldest first) into one sentence. A failed hour outweighs a skipped one, which outweighs a
 * clean one; an hour without runs says nothing.
 */
export function summarizeUptime(ticks: readonly ExecutionUptimeTick[]): UptimeSummary {
  const hours = ticks.length;
  const failedHours = ticks.filter(x => x === 'crit').length;
  const skippedHours = ticks.filter(x => x === 'warn').length;
  const okHours = ticks.filter(x => x === 'ok').length;
  const base = { hours, failedHours, skippedHours };

  if (failedHours > 0) {
    return {
      ...base,
      state: 'crit',
      sentence: `Runs failed in ${failedHours} of the last ${hours} hours`,
      detail: skippedHours > 0 ? `Runs were also skipped in ${hourCount(skippedHours)}.` : null,
    };
  }
  if (skippedHours > 0) {
    return { ...base, state: 'warn', sentence: `Runs were skipped in ${skippedHours} of the last ${hours} hours`, detail: null };
  }
  if (okHours > 0) {
    return { ...base, state: 'ok', sentence: `Every scheduled run succeeded in the last ${hours} hours`, detail: null };
  }
  return { ...base, state: 'idle', sentence: `No runs in the last ${hours} hours`, detail: null };
}

function hourCount(n: number): string {
  return n === 1 ? '1 hour' : `${n} hours`;
}

const STATE_LOOK: Record<UptimeState | 'error', { Icon: LucideIcon; className: string }> = {
  ok: { Icon: CircleCheck, className: 'bg-ok-bg text-ok' },
  warn: { Icon: TriangleAlert, className: 'bg-warn-bg text-warn' },
  crit: { Icon: CircleX, className: 'bg-crit-bg text-crit' },
  idle: { Icon: CircleDashed, className: 'bg-surface-sunk text-text-muted' },
  error: { Icon: CloudOff, className: 'bg-surface-sunk text-text-muted' },
};

// Bar height carries the state as well as colour, so the strip reads without colour too.
const TICK_LOOK: Record<ExecutionUptimeTick, string> = {
  ok: 'h-[62%] bg-ok-fill',
  warn: 'h-[82%] bg-warn-fill',
  crit: 'h-full bg-crit-fill',
  muted: 'h-[30%] border border-border bg-surface-sunk',
};

const TICK_MEANING: Record<ExecutionUptimeTick, string> = {
  ok: 'runs succeeded',
  warn: 'runs skipped',
  crit: 'runs failed',
  muted: 'no runs',
};

const LEGEND: Array<{ label: string; swatch: string }> = [
  { label: 'Succeeded', swatch: 'bg-ok-fill' },
  { label: 'Skipped', swatch: 'bg-warn-fill' },
  { label: 'Failed', swatch: 'bg-crit-fill' },
  { label: 'No runs', swatch: 'border border-border bg-surface-sunk' },
];

const HOUR_MS = 3_600_000;
const HOUR_LABEL = new Intl.DateTimeFormat(undefined, { hour: '2-digit', minute: '2-digit' });

/** The local start time of a tick: the server buckets by UTC hour and the newest tick is the current hour. */
function tickStart(index: number, count: number, reference: number): string {
  const currentHourStart = Math.floor(reference / HOUR_MS) * HOUR_MS;
  return HOUR_LABEL.format(new Date(currentHourStart - (count - 1 - index) * HOUR_MS));
}

export interface StatusBandProps {
  /** The hourly ticks, oldest first; undefined until they load. */
  ticks?: ExecutionUptimeTick[];
  isError: boolean;
  /** When the ticks were fetched (ms since the epoch), to label each hour. */
  updatedAt: number;
}

/** The band across the top of Home: whether the scheduled runs of the last 24 hours went through, hour by hour. */
export function StatusBand({ ticks, isError, updatedAt }: StatusBandProps) {
  if (!ticks) {
    return (
      <section aria-label="Run status">
        <Card className="grid wide:grid-cols-[minmax(0,320px)_minmax(0,1fr)]">
          {isError ? (
            <StateText state="error" sentence="The run status could not be loaded" detail="Use Refresh to try again." />
          ) : (
            <>
              <div
                role="status"
                aria-live="polite"
                className="flex items-center gap-3 border-b border-border px-4 py-3.5 wide:border-b-0 wide:border-r"
              >
                <span className="sr-only">Loading run status</span>
                <Skeleton className="size-10 shrink-0 rounded-full" />
                <div className="flex min-w-0 flex-1 flex-col gap-2">
                  <Skeleton className="h-4 w-56 max-w-full" />
                  <Skeleton className="h-3 w-32" />
                </div>
              </div>
              <div className="px-4 py-3.5">
                <Skeleton className="mb-2 h-3 w-40" />
                <Skeleton className="h-[30px] w-full" />
              </div>
            </>
          )}
        </Card>
      </section>
    );
  }

  const summary = summarizeUptime(ticks);
  return (
    <section aria-label="Run status">
      <Card className="grid wide:grid-cols-[minmax(0,320px)_minmax(0,1fr)]">
        <StateText state={summary.state} sentence={summary.sentence} detail={summary.detail} />
        <div className="min-w-0 px-4 py-3.5">
          <div className="mb-2 flex flex-wrap items-center justify-between gap-x-4 gap-y-1 text-xs text-text-subtle">
            <span>
              <span className="font-medium text-text">Last {summary.hours} hours</span>, one bar per hour
            </span>
            <ul className="m-0 flex list-none flex-wrap items-center gap-x-3 gap-y-1 p-0">
              {LEGEND.map(x => (
                <li key={x.label} className="inline-flex items-center gap-1.5">
                  <span aria-hidden className={cn('inline-block size-2 rounded-[2px]', x.swatch)} />
                  {x.label}
                </li>
              ))}
            </ul>
          </div>
          <div role="img" aria-label={summary.sentence} className="flex h-[30px] items-end gap-[3px]">
            {ticks.map((tick, index) => (
              <span
                key={index}
                title={`${tickStart(index, ticks.length, updatedAt)}, ${TICK_MEANING[tick]}`}
                className={cn('min-w-0 flex-1 rounded-[3px]', TICK_LOOK[tick])}
              />
            ))}
          </div>
          <div className="mt-1.5 flex justify-between text-xs text-text-subtle">
            <span>{summary.hours} hours ago</span>
            <span>now</span>
          </div>
        </div>
      </Card>
    </section>
  );
}

function StateText({
  state,
  sentence,
  detail,
}: {
  state: UptimeState | 'error';
  sentence: string;
  detail: string | null;
}) {
  const look = STATE_LOOK[state];
  return (
    <div className="flex items-center gap-3 border-b border-border px-4 py-3.5 wide:border-b-0 wide:border-r">
      <span aria-hidden className={cn('grid size-10 shrink-0 place-items-center rounded-full', look.className)}>
        <look.Icon className="size-5" strokeWidth={1.75} />
      </span>
      <div className="min-w-0">
        <p className="m-0 text-balance text-[15px] font-semibold leading-snug tracking-[-0.01em] text-text">{sentence}</p>
        {detail && <p className="m-0 mt-0.5 text-sm text-text-muted">{detail}</p>}
      </div>
    </div>
  );
}
