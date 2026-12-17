import { Card } from '@/components/beacon';
import { Sparkline } from '@/components/ui/charts';
import { formatDuration, formatNumber } from '@/lib/format';
import { HomeKpi } from './atoms';
import type { GetHomeTrendsResult } from './queries';

export interface KpiPanelProps {
  /** The trends for the selected range; undefined while they load or when they could not be loaded. */
  trends?: GetHomeTrendsResult;
  loading: boolean;
  days: number;
}

const fmtDelta = (n: number, suffix = '') => (n >= 0 ? `+${n}${suffix}` : `${n}${suffix}`);
const fmtPct = (n: number) => (n >= 0 ? `+${n.toFixed(1)}%` : `${n.toFixed(1)}%`);
const counted = (n: number, one: string, many: string) => `${formatNumber(n)} ${n === 1 ? one : many}`;

/**
 * The main figures of Home in one panel: four columns between hairlines, then the three execution-time figures below
 * a hairline. Two columns below the `wide` breakpoint, one below `rail`.
 */
export function KpiPanel({ trends, loading, days }: KpiPanelProps) {
  const period = days === 1 ? 'the last 24 hours' : `the last ${days} days`;
  const before = days === 1 ? 'the 24 hours before' : `the ${days} days before`;
  const ran = (trends?.queryExecutions30d ?? 0) > 0;
  const noRuns = `No runs in ${period}`;

  return (
    <section aria-label="Key figures">
      <Card>
        <div className="grid grid-cols-1 gap-px bg-border rail:grid-cols-2 wide:grid-cols-4">
          <HomeKpi
            label="Active subscriptions"
            loading={loading}
            value={trends ? formatNumber(trends.totalSubscriptions) : '—'}
            delta={trends ? fmtDelta(trends.subscriptionDelta) : undefined}
            deltaDir={trends && trends.subscriptionDelta >= 0 ? 'up' : 'down'}
            deltaTitle={`Change over ${period}`}
            sub={trends ? `${counted(trends.dataSourcesOnline, 'data source', 'data sources')} online` : null}
            spark={trends ? <Sparkline points={trends.subscriptionsSpark} color="var(--brand-500)" /> : null}
          />
          <HomeKpi
            label="Query executions"
            loading={loading}
            value={trends ? formatNumber(trends.queryExecutions30d) : '—'}
            delta={trends ? fmtPct(trends.queryExecutionsDelta) : undefined}
            deltaDir={trends && trends.queryExecutionsDelta >= 0 ? 'up' : 'down'}
            deltaTitle={`Compared with ${before}`}
            sub={trends ? `In ${period}` : null}
            spark={trends ? <Sparkline points={trends.queriesSpark} color="var(--info)" /> : null}
          />
          <HomeKpi
            label="Notifications sent"
            loading={loading}
            value={trends ? formatNumber(trends.notificationsSent30d) : '—'}
            delta={trends ? fmtDelta(trends.notificationsDelta) : undefined}
            deltaDir={trends && trends.notificationsDelta >= 0 ? 'up' : 'down'}
            deltaTitle={`Compared with ${before}`}
            sub={
              trends
                ? `${counted(trends.recipientsCount, 'recipient', 'recipients')}, ${counted(trends.integrationsCount, 'channel type', 'channel types')}`
                : null
            }
            spark={trends ? <Sparkline points={trends.notificationsSpark} color="var(--warn)" /> : null}
          />
          <HomeKpi
            label="Open anomalies"
            loading={loading}
            value={trends ? formatNumber(trends.anomaliesOpen) : '—'}
            delta={trends ? fmtDelta(trends.anomaliesDelta) : undefined}
            deltaDir={trends && trends.anomaliesDelta <= 0 ? 'down' : 'up'}
            deltaGood={!!trends && trends.anomaliesDelta < 0}
            deltaTitle={`Anomalies detected in ${period}, compared with ${before}`}
            sub={trends ? `${formatNumber(trends.anomaliesAcknowledged)} acknowledged in ${period}` : null}
            spark={trends ? <Sparkline points={trends.anomaliesSpark} color="var(--crit)" /> : null}
          />
        </div>
        <div className="grid grid-cols-1 gap-px border-t border-border bg-border rail:grid-cols-2 wide:grid-cols-3">
          <HomeKpi
            size="md"
            label="Average execution"
            loading={loading}
            value={ran && trends ? formatDuration(trends.avgExecutionMs) : '—'}
            delta={ran && trends ? fmtPct(trends.avgExecutionDeltaPct) : undefined}
            deltaDir={trends && trends.avgExecutionDeltaPct <= 0 ? 'down' : 'up'}
            deltaGood={!!trends && trends.avgExecutionDeltaPct < 0}
            deltaTitle={`Compared with ${before}`}
            sub={trends ? (ran ? `Across all runs in ${period}` : noRuns) : null}
          />
          <HomeKpi
            size="md"
            label="Fastest query"
            loading={loading}
            value={trends?.fastestQueryName != null ? formatDuration(trends.fastestQueryMs) : '—'}
            sub={trends ? <QueryName name={trends.fastestQueryName} fallback={noRuns} /> : null}
          />
          <HomeKpi
            size="md"
            label="Slowest query"
            loading={loading}
            className="rail:col-span-2 wide:col-span-1"
            value={trends?.slowestQueryName != null ? formatDuration(trends.slowestQueryMs) : '—'}
            sub={trends ? <QueryName name={trends.slowestQueryName} fallback={noRuns} /> : null}
          />
        </div>
      </Card>
    </section>
  );
}

function QueryName({ name, fallback }: { name: string | null; fallback: string }) {
  if (!name) return <>{fallback}</>;
  return (
    <span className="block truncate text-text-muted" title={name}>
      {name}
    </span>
  );
}
