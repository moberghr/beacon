import { useMemo, useState } from 'react';
import { Link } from 'react-router-dom';
import {
  RefreshCw,
  Plus,
  Database,
  Users,
  Check,
  AlertCircle,
  Activity,
  TrendingUp,
  Zap,
  ArrowLeftRight,
  Info,
  Home,
  type LucideIcon,
} from 'lucide-react';
import {
  Button,
  Card,
  CardHead,
  CardTitle,
  CardSub,
  CardActions,
  CardBody,
  PageHeader,
  Seg,
  SkeletonLines,
  type SegOption,
} from '@/components/beacon';
import { formatDateTime } from '@/lib/format';
import { useAuth } from '@/auth/useAuth';
import { LineChart, PerfHistogram, type PerfMetric } from '@/components/ui/charts';
import {
  useHomeTrendsQuery,
  useHomeActivityQuery,
  useExecutionUptimeQuery,
  type HomeActivityItem,
} from './queries';
import { ChartSkeleton, FeedItem, LegendKey } from './atoms';
import { MigrationOverviewCard, TaskMgmtCard } from './sections';
import { KpiPanel } from './KpiPanel';
import { NeedsYou } from './NeedsYou';
import { StatusBand, summarizeUptime } from './StatusBand';

// ── Time range helpers ────────────────────────────────────────────────────────

// The trends API granularity is days — a sub-day range can't be honest, so
// the smallest option is 24 hours (days: 1).
const RANGES = [
  { value: '24H', label: '24 hours', days: 1 },
  { value: '7D', label: '7 days', days: 7 },
  { value: '30D', label: '30 days', days: 30 },
  { value: '90D', label: '90 days', days: 90 },
] as const;
type RangeValue = (typeof RANGES)[number]['value'];

const RANGE_OPTIONS: SegOption<RangeValue>[] = RANGES.map(r => ({ value: r.value, label: r.label }));

const PERF_METRICS: SegOption<PerfMetric>[] = [
  { value: 'avg', label: 'avg' },
  { value: 'p50', label: 'p50' },
  { value: 'p95', label: 'p95' },
  { value: 'p99', label: 'p99' },
];

function relativeTime(ts: string): string {
  const diffMs = Date.now() - new Date(ts).getTime();
  const secs = Math.floor(diffMs / 1000);
  if (secs < 0) return 'now'; // future timestamp (clock skew) — never render "-3s"
  if (secs < 60) return `${secs}s`;
  const mins = Math.floor(secs / 60);
  if (mins < 60) return `${mins}m`;
  const hrs = Math.floor(mins / 60);
  if (hrs < 24) return `${hrs}h`;
  return `${Math.floor(hrs / 24)}d`;
}

const feedIconMap: Record<string, LucideIcon> = {
  Info,
  Activity,
  Check,
  Plus,
  AlertCircle,
  Database,
  Users,
  ArrowLeftRight,
};

// ── Main page ─────────────────────────────────────────────────────────────────

export default function HomePage() {
  const [activeRange, setActiveRange] = useState<RangeValue>('30D');
  const [perfMetric, setPerfMetric] = useState<PerfMetric>('avg');

  const days = useMemo(() => RANGES.find(r => r.value === activeRange)?.days ?? 30, [activeRange]);
  const rangeLabel = days === 1 ? 'Last 24 hours' : `Last ${days} days`;

  const { data: auth } = useAuth();
  const {
    data: trends,
    isLoading: trendsLoading,
    isError: trendsError,
    refetch: refetchTrends,
  } = useHomeTrendsQuery(days);
  const { data: activity, isLoading: activityLoading, refetch: refetchActivity } = useHomeActivityQuery();
  const {
    data: uptime,
    isError: uptimeError,
    dataUpdatedAt: uptimeUpdatedAt,
    refetch: refetchUptime,
  } = useExecutionUptimeQuery(24);

  const handleRefresh = () => {
    void refetchTrends();
    void refetchActivity();
    void refetchUptime();
  };

  const perfBuckets = trends?.perfBuckets ?? [];
  const uptimeSummary = uptime?.ticks ? summarizeUptime(uptime.ticks) : undefined;

  // The first word of the display name, as the user wrote it; no greeting without a name.
  const firstName = auth?.displayName?.trim().split(/\s+/)[0] || undefined;

  return (
    <div className="flex flex-col gap-5 p-7">
      <PageHeader
        icon={Home}
        title="Home"
        description={firstName ? `Hello, ${firstName}.` : undefined}
        actions={
          <>
            <Seg ariaLabel="Time range" value={activeRange} onChange={setActiveRange} options={RANGE_OPTIONS} />
            <Button icon={<RefreshCw />} onClick={handleRefresh}>
              Refresh
            </Button>
            <Link to="/queries/new">
              <Button variant="primary" icon={<Plus />}>
                New query
              </Button>
            </Link>
          </>
        }
      />

      <StatusBand ticks={uptime?.ticks} isError={uptimeError} updatedAt={uptimeUpdatedAt} />

      <KpiPanel trends={trends} loading={trendsLoading} days={days} />

      {/* Activity trends + what waits for this user */}
      <div className="grid gap-5 wide:grid-cols-[minmax(0,1.65fr)_minmax(0,1fr)]">
        <Card>
          <CardHead className="flex-wrap">
            <TrendingUp className="size-3.5 text-text-muted" aria-hidden />
            <CardTitle>Activity trends</CardTitle>
            <CardSub>{rangeLabel}</CardSub>
            <CardActions className="gap-3">
              <LegendKey swatch="bg-brand-500" label="Queries" />
              <LegendKey swatch="bg-warn" label="Notifications" />
            </CardActions>
          </CardHead>
          <CardBody>
            {trendsLoading ? (
              <ChartSkeleton label="Loading activity trends" className="h-[240px]" />
            ) : (
              <LineChart
                days={days}
                series={[
                  { name: 'Queries', color: 'var(--brand-500)', data: trends?.queryTrend30d ?? [] },
                  { name: 'Notifs', color: 'var(--warn)', data: trends?.notificationsTrend30d ?? [] },
                ]}
              />
            )}
          </CardBody>
        </Card>

        <NeedsYou
          anomaliesOpen={trends?.anomaliesOpen}
          failedHours={uptimeSummary?.failedHours}
          hours={uptimeSummary?.hours}
          loading={trendsLoading || (!uptime && !uptimeError)}
          incomplete={(!trends && trendsError) || (!uptime && uptimeError)}
        />
      </div>

      {/* Query exec performance + recent activity */}
      <div className="grid gap-5 wide:grid-cols-[minmax(0,1.65fr)_minmax(0,1fr)]">
        <Card>
          <CardHead className="flex-wrap">
            <Zap className="size-3.5 text-text-muted" aria-hidden />
            <CardTitle>Query execution performance</CardTitle>
            <CardSub>{rangeLabel}, all sources</CardSub>
            <CardActions>
              <Seg
                ariaLabel="Execution time measure"
                value={perfMetric}
                onChange={setPerfMetric}
                options={PERF_METRICS}
              />
            </CardActions>
          </CardHead>
          <CardBody>
            {trendsLoading ? (
              <ChartSkeleton label="Loading query execution performance" className="h-[200px]" />
            ) : (
              <PerfHistogram buckets={perfBuckets} metric={perfMetric} />
            )}
            <div className="mt-2 flex flex-wrap items-center gap-x-4 gap-y-1">
              <LegendKey shape="box" swatch="bg-brand-500" label="Typical" />
              <LegendKey shape="box" swatch="bg-warn" label="Above the p95 peak" />
              <LegendKey shape="box" swatch="bg-crit" label="Above 1.5 times the p95 peak" />
            </div>
          </CardBody>
        </Card>

        <Card>
          <CardHead>
            <Activity className="size-3.5 text-text-muted" aria-hidden />
            <CardTitle>Recent activity</CardTitle>
            <CardActions>
              <Link to="/control-tower" className="text-xs font-medium text-brand-600 dark:text-brand-300 hover:underline">
                View all
              </Link>
            </CardActions>
          </CardHead>
          <div className="max-h-[340px] overflow-y-auto">
            {activityLoading ? (
              <SkeletonLines lines={4} label="Loading recent activity" />
            ) : !activity?.items || activity.items.length === 0 ? (
              <p className="m-0 px-4 py-6 text-center text-sm text-text-muted">No recent activity.</p>
            ) : (
              <ul className="m-0 list-none p-0">
                {activity.items.map((item: HomeActivityItem, idx) => (
                  <FeedItem
                    key={`${item.timestamp}-${item.title}-${idx}`}
                    tone={item.tone}
                    Icon={feedIconMap[item.icon] ?? Info}
                    title={item.title}
                    meta={item.meta ?? undefined}
                    time={relativeTime(item.timestamp)}
                    dateTime={item.timestamp}
                    timeTitle={formatDateTime(item.timestamp)}
                  />
                ))}
              </ul>
            )}
          </div>
        </Card>
      </div>

      {/* Bottom row: migration + tasks side by side */}
      <div className="grid items-stretch gap-5 wide:grid-cols-2">
        <MigrationOverviewCard />
        <TaskMgmtCard />
      </div>
    </div>
  );
}
