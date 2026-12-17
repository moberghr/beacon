import { Link } from 'react-router-dom';
import { AlertTriangle, ShieldAlert, UserX } from 'lucide-react';
import { Banner, Pill, Card, SkeletonLines } from '@/components/beacon';
import { Dialog } from '@/components/ui/Dialog';
import { EmptyState } from '@/components/data/EmptyState';
import { formatDateTime, formatNumber, formatRelativeTime } from '@/lib/format';
import { useControlTowerSubscriptionDetail } from './queries';
import { NotificationStatus } from '@/lib/enums';
import {
  type ControlTowerExecutionItem,
  type ControlTowerSubscriptionHealthData,
} from './api';

const STATUS_PILL: Record<NotificationStatus, { label: string; tone: 'ok' | 'warn' | 'crit' | 'info' | 'neutral' }> = {
  [NotificationStatus.Created]: { label: 'Created', tone: 'info' },
  [NotificationStatus.NotificationSent]: { label: 'Sent', tone: 'ok' },
  [NotificationStatus.NotificationSilenced]: { label: 'Silenced', tone: 'neutral' },
  [NotificationStatus.NoResults]: { label: 'No results', tone: 'ok' },
  [NotificationStatus.Timeout]: { label: 'Timeout', tone: 'crit' },
  [NotificationStatus.BelowThreshold]: { label: 'Below threshold', tone: 'neutral' },
  [NotificationStatus.Failed]: { label: 'Failed', tone: 'crit' },
  // Not run: the owner it runs as may not run its query.
  [NotificationStatus.Skipped]: { label: 'Skipped', tone: 'warn' },
};

const SEVERITY_TONE: Record<string, 'ok' | 'warn' | 'crit' | 'info' | 'neutral'> = {
  Low: 'info',
  Medium: 'warn',
  High: 'crit',
  Critical: 'crit',
};

function StatusPill({ status }: { status: NotificationStatus }) {
  const map = STATUS_PILL[status] ?? { label: '?', tone: 'neutral' as const };
  return <Pill tone={map.tone}>{map.label}</Pill>;
}

function ExecutionRow({ exec }: { exec: ControlTowerExecutionItem }) {
  const failed = exec.errorMessage != null && exec.errorMessage !== '';
  return (
    <div className="flex flex-col gap-1 py-2 px-3 border-b border-border last:border-b-0">
      <div className="flex items-center gap-2 text-xs">
        <StatusPill status={exec.notificationStatus} />
        <span className="text-text" title={formatDateTime(exec.createdTime)}>
          {formatRelativeTime(exec.createdTime)}
        </span>
        <span className="text-text-muted">{formatNumber(exec.resultCount)} rows</span>
        <span className="text-text-muted">{Math.round(exec.executionTimeMs)}ms</span>
      </div>
      {failed && (
        <div className="text-2xs text-crit font-mono break-all bg-crit-bg/40 rounded-xs px-2 py-1">
          {exec.errorMessage}
        </div>
      )}
    </div>
  );
}

export function SubscriptionDetailPanel({
  row,
  timeRangeDays,
  onClose,
}: {
  row: ControlTowerSubscriptionHealthData;
  timeRangeDays: number;
  onClose: () => void;
}) {
  const { data: detail, isLoading, isError, error } = useControlTowerSubscriptionDetail(
    row.subscriptionId,
    timeRangeDays,
  );

  return (
    <Dialog
      open
      onClose={onClose}
      size="md"
      title={row.queryName}
      sub={
        <>
          Subscription <span className="mono">#{row.subscriptionId}</span>
          {row.folderPath ? `, ${row.folderPath}` : ''}
        </>
      }
    >
        <div className="flex flex-col gap-4">
          <div className="flex flex-wrap items-center gap-1.5">
            {row.hasAnomalyDetection && <Pill tone="info">Anomaly detection</Pill>}
            {row.aiActorName && <Pill tone="info">AI: {row.aiActorName}</Pill>}
            {row.createTasks && <Pill tone="neutral">Creates tasks</Pill>}
            {row.storeResults && <Pill tone="neutral">Stores results</Pill>}
          </div>
          {row.notApproved && (
            <Banner
              tone="warn"
              icon={<ShieldAlert />}
              title="Not approved"
              sub="The last run was skipped: this query's change is not approved. Save the query to submit its SQL for approval, or restore a version and approve it."
            />
          )}
          {row.ownerNotAuthorized && (
            <Banner
              tone="warn"
              icon={<UserX />}
              title="Owner not authorized"
              sub="Scheduled runs are skipped: the owner they run as may no longer run this query. An Admin can assign another owner on the subscription page."
            />
          )}
          <div className="flex flex-wrap gap-2">
            <Link
              to={`/subscriptions/${row.subscriptionId}`}
              className="inline-flex items-center gap-1.5 bg-surface text-text border border-border-strong rounded-sm text-sm px-2.5 py-1.5 hover:bg-surface-2"
            >
              Open subscription
            </Link>
            {row.unresolvedTaskCount > 0 && (
              <Link
                to={`/tasks?subscriptionId=${row.subscriptionId}`}
                className="inline-flex items-center gap-1.5 bg-transparent text-text-muted border border-transparent rounded-sm text-sm px-2.5 py-1.5 hover:bg-surface-2 hover:text-text"
              >
                {row.unresolvedTaskCount} open task{row.unresolvedTaskCount === 1 ? '' : 's'}
              </Link>
            )}
          </div>

          {isLoading && (
            <SkeletonLines lines={3} label="Loading subscription detail" />
          )}

          {isError && (
            <EmptyState
              icon={<AlertTriangle />}
              title="Failed to load detail"
              description={error instanceof Error ? error.message : 'Unknown error'}
            />
          )}

          {detail && (
            <>
              <section>
                <div className="text-xs font-medium text-text-muted mb-2">
                  Recent executions ({detail.recentExecutions.length})
                </div>
                <Card>
                  {detail.recentExecutions.length === 0 ? (
                    <div className="p-4 text-sm text-text-muted">No executions recorded.</div>
                  ) : (
                    <div>
                      {detail.recentExecutions.map(exec => (
                        <ExecutionRow key={exec.executionId} exec={exec} />
                      ))}
                    </div>
                  )}
                </Card>
              </section>

              <section>
                <div className="text-xs font-medium text-text-muted mb-2">
                  Open tasks ({detail.openTasks.length})
                </div>
                <Card>
                  {detail.openTasks.length === 0 ? (
                    <div className="p-4 text-sm text-text-muted">No open tasks.</div>
                  ) : (
                    <div>
                      {detail.openTasks.map(task => (
                        <Link
                          key={task.taskId}
                          to={`/tasks/${task.taskId}`}
                          className="flex items-center gap-2 px-3 py-2 text-xs border-b border-border last:border-b-0 hover:bg-surface-2"
                        >
                          <span className="text-text font-mono">#{task.taskId}</span>
                          <span className="text-text">{formatNumber(task.latestResultCount)} rows</span>
                          {task.snoozedUntil && (
                            <Pill tone="info">Snoozed</Pill>
                          )}
                          <span className="ml-auto text-text-muted">
                            {formatRelativeTime(task.createdTime)}
                          </span>
                        </Link>
                      ))}
                    </div>
                  )}
                </Card>
              </section>

              <section>
                <div className="text-xs font-medium text-text-muted mb-2">
                  Recent anomalies ({detail.recentAnomalies.length})
                </div>
                <Card>
                  {detail.recentAnomalies.length === 0 ? (
                    <div className="p-4 text-sm text-text-muted">No anomalies in window.</div>
                  ) : (
                    <div>
                      {detail.recentAnomalies.map(a => (
                        <div
                          key={a.anomalyId}
                          className="flex flex-col gap-1 py-2 px-3 border-b border-border last:border-b-0"
                        >
                          <div className="flex items-center gap-2 text-xs">
                            <Pill tone={SEVERITY_TONE[a.severity] ?? 'neutral'}>{a.severity}</Pill>
                            <span className="text-text" title={formatDateTime(a.detectedTime)}>
                              {formatRelativeTime(a.detectedTime)}
                            </span>
                            <span className="text-text-muted">value {a.currentValue}</span>
                            {a.acknowledged && (
                              <Pill tone="neutral" className="ml-auto">
                                ack
                              </Pill>
                            )}
                          </div>
                          {a.explanation && (
                            <div className="text-2xs text-text-muted">{a.explanation}</div>
                          )}
                        </div>
                      ))}
                    </div>
                  )}
                </Card>
              </section>

              <section className="text-2xs text-text-subtle">
                Cron: <code className="font-mono">{detail.cronExpression}</code>, window{' '}
                {detail.timeRangeDays}d
              </section>
            </>
          )}
        </div>
    </Dialog>
  );
}
