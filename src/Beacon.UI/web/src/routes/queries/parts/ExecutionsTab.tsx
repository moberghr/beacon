import { Zap } from 'lucide-react';
import { EmptyState } from '@/components/data/EmptyState';
import { tableStyles } from '@/components/data/tableStyles';
import { cn } from '@/lib/utils';
import { formatDate } from '@/lib/format';
import type { ExecutionTimeDataPoint, NotificationStatisticsEntry } from '../queries';

interface ExecutionsTabProps {
  notificationHistory: NotificationStatisticsEntry[];
  executionTimeHistory: ExecutionTimeDataPoint[];
}

/**
 * Per-day rollup of executions, notifications and timing.
 */
export function ExecutionsTab({ notificationHistory, executionTimeHistory }: ExecutionsTabProps) {
  const merged = mergeByDate(notificationHistory, executionTimeHistory);

  if (merged.length === 0) {
    return (
      <div className="p-4">
        <EmptyState
          icon={<Zap size={20} />}
          title="No executions recorded"
          description="Executions are recorded when a subscription runs this query. Execute query previews are not counted."
        />
      </div>
    );
  }

  const thClass = tableStyles.headCell;
  const thRight = cn(tableStyles.headCell, tableStyles.numeric);
  const tdClass = tableStyles.cell;
  const tdRight = cn(tableStyles.cell, tableStyles.numeric);

  return (
    <div className="overflow-x-auto">
      <div className={tableStyles.frame}>
      <table className={tableStyles.table}>
        <thead>
          <tr className={tableStyles.headRow}>
            <th scope="col" className={thClass}>Date</th>
            <th scope="col" className={thRight}>Executions</th>
            <th scope="col" className={thRight}>Successful</th>
            <th scope="col" className={thRight}>Failed</th>
            <th scope="col" className={thRight}>Success rate</th>
            <th scope="col" className={thRight}>Avg ms</th>
            <th scope="col" className={thRight}>Min to max ms</th>
          </tr>
        </thead>
        <tbody>
          {merged.map(row => (
            <tr key={row.date} className={tableStyles.row}>
              <td className={tdClass}>{formatDate(row.date)}</td>
              <td className={tdRight}>{row.totalExecutions}</td>
              <td className={tdRight}>{row.successfulNotifications}</td>
              <td className={tdRight}>
                {row.failedExecutions > 0
                  ? <span className="text-crit">{row.failedExecutions}</span>
                  : 0}
              </td>
              <td className={tdRight}>
                {row.totalExecutions > 0 ? `${row.successRate.toFixed(1)}%` : '—'}
              </td>
              <td className={tdRight}>
                {row.avgMs == null ? '—' : row.avgMs.toFixed(2)}
              </td>
              <td className={cn(tdRight, 'text-text-subtle')}>
                {row.minMs == null || row.maxMs == null
                  ? '—'
                  : `${row.minMs.toFixed(1)} to ${row.maxMs.toFixed(1)}`}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
      </div>
    </div>
  );
}

interface MergedRow {
  date: string;
  totalExecutions: number;
  successfulNotifications: number;
  failedExecutions: number;
  successRate: number;
  avgMs: number | null;
  minMs: number | null;
  maxMs: number | null;
}

function mergeByDate(
  notif: NotificationStatisticsEntry[],
  timing: ExecutionTimeDataPoint[],
): MergedRow[] {
  const map = new Map<string, MergedRow>();

  for (const n of notif) {
    const key = isoDate(n.date);
    map.set(key, {
      date: key,
      totalExecutions: n.totalExecutions,
      successfulNotifications: n.successfulNotifications,
      failedExecutions: n.failedExecutions,
      successRate: n.successRate,
      avgMs: null,
      minMs: null,
      maxMs: null,
    });
  }

  for (const t of timing) {
    const key = isoDate(t.date);
    const existing = map.get(key);
    if (existing) {
      existing.avgMs = t.avgExecutionTimeMs;
      existing.minMs = t.minExecutionTimeMs;
      existing.maxMs = t.maxExecutionTimeMs;
    } else {
      map.set(key, {
        date: key,
        totalExecutions: 0,
        successfulNotifications: 0,
        failedExecutions: 0,
        successRate: 0,
        avgMs: t.avgExecutionTimeMs,
        minMs: t.minExecutionTimeMs,
        maxMs: t.maxExecutionTimeMs,
      });
    }
  }

  return Array.from(map.values()).toSorted((a, b) => b.date.localeCompare(a.date));
}

function isoDate(value: string): string {
  const d = new Date(value);
  if (Number.isNaN(d.getTime())) return value;
  return d.toISOString().slice(0, 10);
}
