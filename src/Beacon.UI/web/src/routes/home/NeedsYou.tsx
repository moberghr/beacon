import { Link } from 'react-router-dom';
import { CircleAlert, CircleX, TriangleAlert, type LucideIcon } from 'lucide-react';
import { Card, CardHead, CardTitle, SkeletonLines } from '@/components/beacon';
import { useVisibleNav } from '@/components/layout/nav';
import { formatNumber } from '@/lib/format';
import { cn } from '@/lib/utils';

export interface NeedsYouProps {
  /** Unacknowledged anomalies; undefined while unknown. */
  anomaliesOpen?: number;
  /** Hours of the status band in which a run failed; undefined while unknown. */
  failedHours?: number;
  /** How many hours the status band covers. */
  hours?: number;
  loading: boolean;
  /** Something the list is built from could not be loaded, so it may miss an item. */
  incomplete: boolean;
}

type NeedTone = 'crit' | 'brand';

interface Need {
  key: string;
  Icon: LucideIcon;
  tone: NeedTone;
  text: string;
  /** The page to act on, when this user sees it. */
  to?: string;
  action: string;
}

const NEED_TONE: Record<NeedTone, string> = {
  crit: 'bg-crit-bg text-crit',
  brand: 'bg-brand-50 text-brand-600 dark:text-brand-300',
};

/**
 * What waits for this user, built only from what Home and the shell already load: failed runs in the status band,
 * open anomalies, and the attention badges of the navigation (AI actor plans to decide today). A row links to its
 * page only when the navigation shows that page to this user.
 */
export function NeedsYou({ anomaliesOpen, failedHours, hours, loading, incomplete }: NeedsYouProps) {
  const nav = useVisibleNav();
  const visible = new Set(nav.sections.flatMap(section => section.items.map(item => item.slug)));
  const linkIfVisible = (slug: string) => (visible.has(slug) ? `/${slug}` : undefined);

  const needs: Need[] = [];
  if (failedHours != null && failedHours > 0) {
    needs.push({
      key: 'failed-runs',
      Icon: CircleX,
      tone: 'crit',
      text: `Runs failed in ${failedHours} of the last ${hours ?? 24} hours`,
      // The notifications page is the run history: every scheduled run with its status.
      to: linkIfVisible('notifications'),
      action: 'Open notifications',
    });
  }
  if (anomaliesOpen != null && anomaliesOpen > 0) {
    needs.push({
      key: 'anomalies',
      Icon: TriangleAlert,
      tone: 'crit',
      text: `${formatNumber(anomaliesOpen)} open ${anomaliesOpen === 1 ? 'anomaly' : 'anomalies'}`,
      // The control tower lists each subscription's anomalies.
      to: linkIfVisible('control-tower'),
      action: 'Open control tower',
    });
  }
  for (const section of nav.sections) {
    for (const item of section.items) {
      const attention = nav.attention[item.slug];
      if (attention) {
        needs.push({
          key: item.slug,
          Icon: item.Icon,
          tone: 'brand',
          text: attention.label,
          to: `/${item.slug}`,
          action: `Open ${item.name}`,
        });
      }
    }
  }

  return (
    <Card>
      <CardHead>
        <CircleAlert className="size-3.5 text-text-muted" aria-hidden />
        <CardTitle>Needs you</CardTitle>
        {!loading && needs.length > 0 && (
          <span className="rounded-full border border-border bg-surface-sunk px-1.5 text-xs text-text-muted tabular-nums">
            {needs.length}
          </span>
        )}
      </CardHead>
      {loading ? (
        <SkeletonLines lines={3} label="Loading what needs you" />
      ) : (
        <>
          {needs.length > 0 && (
            <ul className="m-0 list-none p-0">
              {needs.map(need => (
                <li key={need.key} className="flex items-center gap-2.5 border-b border-border px-4 py-2.5 last:border-b-0">
                  <span
                    aria-hidden
                    className={cn('grid size-[26px] shrink-0 place-items-center rounded-[7px]', NEED_TONE[need.tone])}
                  >
                    <need.Icon size={14} />
                  </span>
                  <span className="min-w-0 flex-1 text-sm text-text">{need.text}</span>
                  {need.to && (
                    <Link
                      to={need.to}
                      className="shrink-0 whitespace-nowrap rounded-sm border border-border-strong bg-surface px-2 py-1 text-xs font-medium text-text hover:border-text-subtle hover:bg-surface-2"
                    >
                      {need.action}
                    </Link>
                  )}
                </li>
              ))}
            </ul>
          )}
          {needs.length === 0 && !incomplete && (
            <p className="m-0 px-4 py-5 text-sm text-text-muted">Nothing needs you right now.</p>
          )}
          {incomplete && (
            <p className={cn('m-0 px-4 py-3 text-xs text-text-muted', needs.length > 0 && 'border-t border-border')}>
              Some of what this list checks could not be loaded, so it may be incomplete.
            </p>
          )}
        </>
      )}
    </Card>
  );
}
