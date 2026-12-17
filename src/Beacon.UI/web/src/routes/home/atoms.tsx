import { type ReactNode } from 'react';
import { ArrowDown, ArrowUp, Info, type LucideIcon } from 'lucide-react';
import { Skeleton } from '@/components/beacon';
import { cn } from '@/lib/utils';

export interface HomeKpiProps {
  label: string;
  value: ReactNode;
  /** While the figure loads: skeletons stand in for the value, the sparkline and the sub text. */
  loading?: boolean;
  sub?: ReactNode;
  delta?: string;
  deltaDir?: 'up' | 'down';
  /** The change is good news (fewer anomalies, a shorter run time). Any other change reads neutral. */
  deltaGood?: boolean;
  /** What the delta compares with, shown as its tooltip. */
  deltaTitle?: string;
  spark?: ReactNode;
  /** `md` for the panel's second row of smaller figures. */
  size?: 'lg' | 'md';
  className?: string;
}

/** One figure of the Home KPI panel: a column between hairlines, so it carries no border of its own. */
export function HomeKpi({
  label,
  value,
  loading = false,
  sub,
  delta,
  deltaDir,
  deltaGood = false,
  deltaTitle,
  spark,
  size = 'lg',
  className,
}: HomeKpiProps) {
  return (
    <div className={cn('flex min-w-0 flex-col bg-surface px-4 pb-3 pt-3.5', className)}>
      <div className="text-xs text-text-muted">{label}</div>
      <div className="mt-1 flex min-w-0 flex-wrap items-baseline gap-x-2 gap-y-0.5">
        {loading ? (
          <Skeleton className={cn('my-1', size === 'lg' ? 'h-6 w-20' : 'h-5 w-16')} />
        ) : (
          <span
            className={cn(
              'font-semibold leading-tight tracking-[-0.02em] tabular-nums text-text',
              size === 'lg' ? 'text-[24px]' : 'text-[18px]',
            )}
          >
            {value}
          </span>
        )}
        {!loading && delta && (
          <span
            title={deltaTitle}
            className={cn(
              'inline-flex items-center gap-0.5 text-xs font-medium tabular-nums',
              deltaGood ? 'text-ok' : 'text-text-muted',
            )}
          >
            {deltaDir === 'up' ? <ArrowUp size={11} aria-hidden /> : <ArrowDown size={11} aria-hidden />}
            {delta}
          </span>
        )}
      </div>
      {spark !== undefined && (
        // The sparkline draws in a fixed box: stretched to the column, its stroke keeps its width.
        <div className="mt-2 h-7 [&>svg]:block [&>svg]:h-7 [&>svg]:w-full [&_path]:[vector-effect:non-scaling-stroke]">
          {loading ? <Skeleton className="h-7 w-full" /> : spark}
        </div>
      )}
      {sub !== undefined && (
        <div className="mt-1.5 min-w-0 text-xs text-text-subtle">
          {loading ? <Skeleton className="my-0.5 h-2.5 w-28" /> : sub}
        </div>
      )}
    </div>
  );
}

export interface MiniProps {
  label: string;
  value: ReactNode;
  loading?: boolean;
  /** Colours the figure, for a count that asks for attention. */
  tone?: 'crit' | 'warn';
}

/** A small figure in a row of figures between hairlines (the summary cards at the bottom of Home). */
export function Mini({ label, value, loading = false, tone }: MiniProps) {
  return (
    <div className="flex min-w-0 flex-col gap-0.5 bg-surface px-4 py-3">
      <div className="text-xs text-text-muted">{label}</div>
      {loading ? (
        <Skeleton className="my-1 h-5 w-12" />
      ) : (
        <div
          className={cn(
            'text-lg font-semibold tracking-tightish tabular-nums',
            tone === 'crit' ? 'text-crit' : tone === 'warn' ? 'text-warn' : 'text-text',
          )}
        >
          {value}
        </div>
      )}
    </div>
  );
}

/**
 * A chart-sized placeholder while a chart's data loads; it announces what is loading. `className` sets the chart's
 * height (a literal class such as `h-[240px]`).
 */
export function ChartSkeleton({ label, className }: { label: string; className: string }) {
  return (
    <div role="status" aria-live="polite">
      <span className="sr-only">{label}</span>
      <Skeleton className={cn('w-full rounded-sm', className)} />
    </div>
  );
}

/** One key of a chart legend: a short line (a line chart's series) or a box (a bar's colour) and its name. */
export function LegendKey({ swatch, label, shape = 'line' }: { swatch: string; label: string; shape?: 'line' | 'box' }) {
  return (
    <span className="inline-flex items-center gap-1.5 text-xs text-text-muted">
      <span aria-hidden className={cn(shape === 'line' ? 'h-0.5 w-3 rounded-full' : 'size-2 rounded-[2px]', swatch)} />
      {label}
    </span>
  );
}

const feedTone: Record<string, { bg: string; fg: string }> = {
  ok: { bg: 'bg-ok-bg', fg: 'text-ok' },
  warn: { bg: 'bg-warn-bg', fg: 'text-warn' },
  crit: { bg: 'bg-crit-bg', fg: 'text-crit' },
  info: { bg: 'bg-info-bg', fg: 'text-info' },
  brand: { bg: 'bg-brand-50', fg: 'text-brand-600 dark:text-brand-300' },
};

export interface FeedItemProps {
  tone?: string;
  Icon?: LucideIcon;
  title: string;
  meta?: string | null;
  /** How long ago, short: "5m". */
  time: string;
  /** The moment itself, for the `<time>` element and its tooltip. */
  dateTime?: string;
  timeTitle?: string;
}

/** One entry of the Recent activity feed; render it inside a `<ul>`. */
export function FeedItem({ tone = 'info', Icon = Info, title, meta, time, dateTime, timeTitle }: FeedItemProps) {
  const c = feedTone[tone] ?? feedTone.info;
  return (
    <li className="flex items-start gap-2.5 border-b border-border px-4 py-2.5 last:border-b-0">
      <span aria-hidden className={cn('grid size-[26px] shrink-0 place-items-center rounded-[7px]', c.bg, c.fg)}>
        <Icon size={14} />
      </span>
      <div className="min-w-0 flex-1">
        <div className="text-sm text-text">{title}</div>
        {meta && <div className="mt-0.5 text-xs text-text-muted">{meta}</div>}
      </div>
      <time dateTime={dateTime} title={timeTitle} className="whitespace-nowrap pt-0.5 text-xs text-text-subtle">
        {time}
      </time>
    </li>
  );
}
