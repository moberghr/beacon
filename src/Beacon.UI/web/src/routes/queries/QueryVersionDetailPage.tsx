import { useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { AlertTriangle, ArrowLeftRight, Layers, RefreshCw, Search } from 'lucide-react';
import { Card, CardBody, Button, PageHeader, Pill, SkeletonLines } from '@/components/beacon';
import { EmptyState } from '@/components/data/EmptyState';
import { formatDateTime } from '@/lib/format';
import { QueryVersionStatus } from '@/lib/enums';
import {
  QUERY_VERSION_STATUS_LABEL,
  isRestorable,
  useQueryDetailQuery,
  useQueryVersionDetailQuery,
  useRestoreQueryVersion,
  type QueryVersionStepSnapshot,
} from './queries';

export default function QueryVersionDetailPage() {
  const { id, versionId } = useParams();
  const navigate = useNavigate();
  const queryId = id ? Number.parseInt(id, 10) : Number.NaN;
  const versionIdNum = versionId ? Number.parseInt(versionId, 10) : Number.NaN;

  const currentQuery = useQueryDetailQuery(Number.isNaN(queryId) ? undefined : queryId);
  const versionQuery = useQueryVersionDetailQuery(Number.isNaN(versionIdNum) ? undefined : versionIdNum);
  const restoreMutation = useRestoreQueryVersion(queryId);
  const [restoreConfirm, setRestoreConfirm] = useState(false);

  if (Number.isNaN(queryId) || Number.isNaN(versionIdNum)) {
    return (
      <div className="flex flex-col gap-5 p-7">
        <PageHeader icon={Search} title="Query version" parent={{ label: 'Queries', to: '/queries' }} />
        <EmptyState icon={<AlertTriangle size={20} />} title="Invalid id in URL" />
      </div>
    );
  }

  if (versionQuery.isError) {
    return (
      <div className="flex flex-col gap-5 p-7">
        <PageHeader icon={Search} title="Query version" parent={{ label: 'Queries', to: '/queries' }} />
        <EmptyState
          icon={<AlertTriangle size={20} />}
          title="Failed to load version"
          description={versionQuery.error instanceof Error ? versionQuery.error.message : 'Unknown error'}
        />
      </div>
    );
  }

  const version = versionQuery.data;
  const current = currentQuery.data;

  const handleRestore = async () => {
    try {
      const result = await restoreMutation.mutateAsync(versionIdNum);
      setRestoreConfirm(false);
      // A restore that waits for approval changed nothing live: its pending version is in the history.
      void navigate(result.submittedForApproval ? `/queries/${queryId}/versions` : `/queries/${queryId}`);
    } catch {
      // Error toast already raised by the restore mutation hook.
    }
  };

  return (
    <div className="flex flex-col gap-5 p-7">
      <PageHeader
        icon={Search}
        title={`Version v${version?.versionNumber ?? versionId}`}
        parent={[
          { label: 'Queries', to: '/queries' },
          { label: 'Versions', to: `/queries/${queryId}/versions` },
        ]}
        description={
          [
            version?.createdTime ? formatDateTime(version.createdTime) : '—',
            version?.createdByUserName && `by ${version.createdByUserName}`,
            version?.changeSource,
            version?.changeReason && `"${version.changeReason}"`,
          ]
            .filter(Boolean)
            .join(', ')
        }
        actions={
          <div className="flex gap-2">
            <Link to={`/queries/${queryId}`}>
              <Button icon={<ArrowLeftRight />}>Current version</Button>
            </Link>
            {!isRestorable(version?.status) ? null : !restoreConfirm ? (
              <Button
                variant="primary"
                icon={<RefreshCw />}
                onClick={() => setRestoreConfirm(true)}
                disabled={restoreMutation.isPending}
              >
                Restore this version
              </Button>
            ) : (
              <>
                <Button onClick={() => setRestoreConfirm(false)}>Cancel</Button>
                <Button
                  variant="primary"
                  onClick={handleRestore}
                  disabled={restoreMutation.isPending}
                >
                  {restoreMutation.isPending ? 'Restoring…' : 'Confirm restore'}
                </Button>
              </>
            )}
          </div>
        }
      />

      {versionQuery.isLoading && (
        <SkeletonLines lines={3} label="Loading version" />
      )}

      {version && (
        <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
          <Card>
            <CardBody>
              <div className="font-semibold mb-2 flex items-center gap-2">
                This version <Pill>v{version.versionNumber}</Pill>
                {version.status != null && (
                  <Pill tone={version.status === QueryVersionStatus.Active ? 'ok' : 'neutral'}>
                    {QUERY_VERSION_STATUS_LABEL[version.status] ?? `status ${version.status}`}
                  </Pill>
                )}
              </div>
              <div className="text-text-muted text-xs mb-2">
                {version.name}, {(version.steps ?? []).length} step{(version.steps ?? []).length === 1 ? '' : 's'}
              </div>
              {(version.steps ?? []).map(step => (
                <StepBlock key={step.stepOrder} step={step} label="version" />
              ))}
              {version.finalQuery && (
                <div className="mt-3">
                  <div className="text-text-muted text-xs mb-1">Final query</div>
                  <pre className="m-0 p-2.5 bg-surface-2 border border-border rounded-sm mono text-xs overflow-x-auto whitespace-pre-wrap">
                    {version.finalQuery}
                  </pre>
                </div>
              )}
            </CardBody>
          </Card>

          <Card>
            <CardBody>
              <div className="font-semibold mb-2 flex items-center gap-2">
                Current version <Pill tone="ok">live</Pill>
              </div>
              {currentQuery.isLoading && <SkeletonLines lines={3} label="Loading current version" />}
              {current && (
                <>
                  <div className="text-text-muted text-xs mb-2">
                    {current.name}, {current.steps.length} step{current.steps.length === 1 ? '' : 's'}
                  </div>
                  {current.steps.map(step => (
                    <StepBlock
                      key={step.stepOrder}
                      step={{ stepOrder: step.stepOrder, stepName: step.name, sqlValue: step.sqlValue }}
                      label="current"
                    />
                  ))}
                  {current.finalQuery && (
                    <div className="mt-3">
                      <div className="text-text-muted text-xs mb-1">Final query</div>
                      <pre className="m-0 p-2.5 bg-surface-2 border border-border rounded-sm mono text-xs overflow-x-auto whitespace-pre-wrap">
                        {current.finalQuery}
                      </pre>
                    </div>
                  )}
                </>
              )}
            </CardBody>
          </Card>
        </div>
      )}

      {version && (version.steps ?? []).length === 0 && !currentQuery.isLoading && (
        <EmptyState
          icon={<Layers size={20} />}
          title="No steps in this version"
          description="This version snapshot has no step data recorded."
        />
      )}
    </div>
  );
}

interface StepBlockStep {
  stepOrder?: number;
  stepName?: string | null;
  sqlValue?: string | null;
}

function StepBlock({ step }: { step: StepBlockStep | QueryVersionStepSnapshot; label?: string }) {
  const name = (step as StepBlockStep).stepName ?? (step as QueryVersionStepSnapshot).name ?? `Step ${step.stepOrder}`;
  const sql = step.sqlValue ?? '';

  return (
    <div className="mb-2.5">
      <div className="flex items-center gap-2 mb-1">
        <span className="text-text-muted text-2xs">Step {step.stepOrder}</span>
        <span className="text-xs font-medium">{name}</span>
      </div>
      <pre className="m-0 p-2.5 bg-surface-2 border border-border rounded-sm mono text-xs overflow-x-auto max-h-[200px] whitespace-pre-wrap">
        {sql || <span className="text-text-muted">(empty)</span>}
      </pre>
    </div>
  );
}
