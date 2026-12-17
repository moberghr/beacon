import { Link } from 'react-router-dom';
import { ArrowLeftRight, Check } from 'lucide-react';
import {
  Card,
  CardHead,
  CardTitle,
  CardSub,
  CardActions,
} from '@/components/beacon';
import { formatNumber } from '@/lib/format';
import { Mini } from './atoms';
import { useHomeMigrationSummaryQuery, useHomeTaskSummaryQuery } from './queries';
import { useAccess } from '@/auth/useAuth';

/**
 * Migration overview card — total jobs, successful and errored runs, executions.
 * Self-contained: owns its own query hook and renders four figures. The totals and the jobs are a
 * MigrationOperator's (an Admin holds it); everyone else gets zeros and no link. Not shown at all while the
 * deployment does not run migrations.
 */
export function MigrationOverviewCard() {
  const access = useAccess();
  const { data, isLoading } = useHomeMigrationSummaryQuery(access.migrationsEnabled);
  const opensJobs = access.opensMigrations;

  if (!access.migrationsEnabled) return null;

  const total = data?.total ?? 0;
  const successful = data?.successful ?? 0;
  const executions = data?.executions ?? 0;
  const errored = data?.errored ?? 0;

  return (
    <Card>
      <CardHead>
        <ArrowLeftRight className="size-3.5 text-text-muted" aria-hidden />
        <CardTitle>Data migration</CardTitle>
        {opensJobs && (
          <CardActions>
            <Link
              to="/migration-history"
              className="text-xs font-medium text-brand-600 dark:text-brand-300 hover:underline"
            >
              Open jobs
            </Link>
          </CardActions>
        )}
      </CardHead>
      <div className="grid grid-cols-2 gap-px bg-border rail:grid-cols-4">
        <Mini label="Total jobs" value={formatNumber(total)} loading={isLoading} />
        <Mini label="Successful" value={formatNumber(successful)} loading={isLoading} />
        <Mini label="Executions" value={formatNumber(executions)} loading={isLoading} />
        <Mini label="Errored" value={formatNumber(errored)} loading={isLoading} tone={errored > 0 ? 'crit' : undefined} />
      </div>
    </Card>
  );
}

/**
 * Task management overview card — total / open / resolved.
 */
export function TaskMgmtCard() {
  const { data, isLoading } = useHomeTaskSummaryQuery();

  const total = data?.total ?? 0;
  const open = data?.open ?? 0;
  const resolved = data?.resolved ?? 0;

  return (
    <Card>
      <CardHead>
        <Check className="size-3.5 text-text-muted" aria-hidden />
        <CardTitle>Task management</CardTitle>
        {!isLoading && <CardSub>{formatNumber(open)} unresolved</CardSub>}
      </CardHead>
      <div className="grid grid-cols-3 gap-px bg-border">
        <Mini label="Total" value={formatNumber(total)} loading={isLoading} />
        <Mini label="Open" value={formatNumber(open)} loading={isLoading} />
        <Mini label="Resolved" value={formatNumber(resolved)} loading={isLoading} />
      </div>
    </Card>
  );
}
