import { cn } from '@/lib/utils';

interface SkeletonProps {
  className?: string;
}

/** One placeholder bar. Size it with width and height utilities; it is hidden from assistive technology. */
export function Skeleton({ className }: SkeletonProps) {
  return <span aria-hidden className={cn('block h-3 rounded-sm bg-border animate-skeleton', className)} />;
}

interface SkeletonLinesProps {
  /** How many lines to draw. */
  lines?: number;
  /** What is loading, for screen readers: "Loading queries". */
  label?: string;
  className?: string;
}

const LINE_WIDTHS = ['w-3/4', 'w-full', 'w-5/6', 'w-2/3', 'w-11/12'];

/**
 * The loading state of a panel or a page section: a few bars of uneven width in place of the text "Loading…".
 * It announces `label` once through a polite status region, so a screen reader hears what is loading.
 */
export function SkeletonLines({ lines = 3, label = 'Loading', className }: SkeletonLinesProps) {
  return (
    <div role="status" aria-live="polite" className={cn('flex flex-col gap-2.5 p-5', className)}>
      <span className="sr-only">{label}</span>
      {Array.from({ length: lines }, (_, index) => (
        <Skeleton key={index} className={LINE_WIDTHS[index % LINE_WIDTHS.length]} />
      ))}
    </div>
  );
}
