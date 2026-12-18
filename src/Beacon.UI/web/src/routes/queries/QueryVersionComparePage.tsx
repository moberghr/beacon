import { Link, useParams, useSearchParams } from 'react-router-dom';
import { AlertTriangle, Search } from 'lucide-react';
import { Card, CardBody, PageHeader, Pill, SkeletonLines } from '@/components/beacon';
import { EmptyState } from '@/components/data/EmptyState';
import { formatDateTime } from '@/lib/format';
import {
  QUERY_VERSION_STATUS_LABEL,
  useQueryVersionDiff,
  type QueryVersionDetail,
  type QueryVersionStepDiff,
  type QueryVersionStepSnapshot,
  type StepDiffType,
} from './queries';

const DIFF_LABEL: Record<StepDiffType, string> = { 0: 'Unchanged', 1: 'Changed', 2: 'Added', 3: 'Removed' };
const DIFF_TONE: Record<StepDiffType, 'neutral' | 'warn' | 'ok' | 'crit'> = { 0: 'neutral', 1: 'warn', 2: 'ok', 3: 'crit' };

function idOf(value: string | null): number {
  return value !== null && /^\d+$/.test(value) ? Number(value) : Number.NaN;
}

/** Two versions of one query side by side (`?a=` on the left, `?b=` on the right), steps paired by their place in the run. */
export default function QueryVersionComparePage() {
  const { id } = useParams();
  const [searchParams] = useSearchParams();
  const queryId = idOf(id ?? null);
  const versionIdA = idOf(searchParams.get('a'));
  const versionIdB = idOf(searchParams.get('b'));
  const valid = !Number.isNaN(queryId) && !Number.isNaN(versionIdA) && !Number.isNaN(versionIdB) && versionIdA !== versionIdB;
  const diffQuery = useQueryVersionDiff(valid ? versionIdA : undefined, valid ? versionIdB : undefined);
  const diff = diffQuery.data;
  const parent = Number.isNaN(queryId)
    ? [{ label: 'Queries', to: '/queries' }]
    : [{ label: 'Queries', to: '/queries' }, { label: 'Versions', to: `/queries/${queryId}/versions` }];

  if (!valid) {
    return (
      <div className="flex flex-col gap-5 p-7">
        <PageHeader icon={Search} title="Compare versions" parent={parent} />
        <EmptyState icon={<AlertTriangle size={20} />} title="Choose two versions" description="Tick two different versions in the version list, then choose Compare." />
      </div>
    );
  }

  const changedSteps = diff?.stepDiffs.filter(x => x.diffType !== 0).length ?? 0;
  const nothingChanged = diff !== undefined && changedSteps === 0 && !diff.nameChanged && !diff.descriptionChanged && !diff.finalQueryChanged;

  return (
    <div className="flex flex-col gap-5 p-7">
      <PageHeader
        icon={Search}
        title={diff ? `v${diff.versionA.versionNumber} compared with v${diff.versionB.versionNumber}` : 'Compare versions'}
        parent={parent}
        description={diff ? `${diff.versionB.name}: what version ${diff.versionB.versionNumber} changed from version ${diff.versionA.versionNumber}.` : undefined}
      />

      {diffQuery.isLoading && <SkeletonLines lines={4} label="Loading the comparison" />}

      {diffQuery.isError && (
        <EmptyState
          icon={<AlertTriangle size={20} />}
          title="The versions could not be compared"
          description={diffQuery.error instanceof Error ? diffQuery.error.message : 'Unknown error'}
        />
      )}

      {diff && (
        <>
          <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
            <VersionHead version={diff.versionA} queryId={queryId} />
            <VersionHead version={diff.versionB} queryId={queryId} />
          </div>

          {nothingChanged && (
            <EmptyState title="No differences" description="The two versions have the same name, description, steps and final query." />
          )}

          {diff.nameChanged && <TextChange label="Name" before={diff.versionA.name} after={diff.versionB.name} />}
          {diff.descriptionChanged && <TextChange label="Description" before={diff.versionA.description} after={diff.versionB.description} />}

          {diff.stepDiffs.map((x, index) => <StepChange key={index} step={x} />)}

          {(diff.versionA.finalQuery || diff.versionB.finalQuery) && (
            <TextChange
              label="Final query"
              mono
              changed={diff.finalQueryChanged}
              before={diff.versionA.finalQuery}
              after={diff.versionB.finalQuery}
            />
          )}
        </>
      )}
    </div>
  );
}

function VersionHead({ version, queryId }: { version: QueryVersionDetail; queryId: number }) {
  return (
    <Card>
      <CardBody>
        <div className="font-semibold flex items-center gap-2">
          <Link className="hover:underline" to={`/queries/${queryId}/versions/${version.id}`}>Version {version.versionNumber}</Link>
          <Pill>{QUERY_VERSION_STATUS_LABEL[version.status] ?? `status ${version.status}`}</Pill>
        </div>
        <div className="text-text-muted text-xs mt-1">
          {[formatDateTime(version.createdTime), version.createdByUserName && `by ${version.createdByUserName}`, version.changeSource, version.changeReason && `"${version.changeReason}"`]
            .filter(Boolean)
            .join(', ')}
        </div>
      </CardBody>
    </Card>
  );
}

function StepChange({ step }: { step: QueryVersionStepDiff }) {
  const name = step.stepB?.name ?? step.stepA?.name ?? `Step ${step.stepOrder}`;
  return (
    <Card>
      <CardBody>
        <div className="font-semibold mb-2 flex items-center gap-2">
          <span className="text-text-muted">Step {step.stepOrder}</span> {name}
          <Pill tone={DIFF_TONE[step.diffType]}>{DIFF_LABEL[step.diffType] ?? 'Changed'}</Pill>
        </div>
        {step.diffType === 0
          ? <StepSide step={step.stepB ?? step.stepA} />
          : (
            <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
              <StepSide step={step.stepA} absent="Not in this version" />
              <StepSide step={step.stepB} absent="Not in this version" />
            </div>
          )}
      </CardBody>
    </Card>
  );
}

function StepSide({ step, absent }: { step: QueryVersionStepSnapshot | null; absent?: string }) {
  if (!step) {
    return <div className="text-text-muted text-xs">{absent}</div>;
  }

  return (
    <div className="min-w-0">
      <div className="text-text-muted text-xs mb-1">{step.dataSourceName}</div>
      <pre className="m-0 p-2.5 bg-surface-2 border border-border rounded-sm mono text-xs overflow-x-auto whitespace-pre-wrap">{step.sqlValue}</pre>
    </div>
  );
}

function TextChange({ label, before, after, mono, changed = true }: { label: string; before: string | null; after: string | null; mono?: boolean; changed?: boolean }) {
  const block = mono
    ? 'm-0 p-2.5 bg-surface-2 border border-border rounded-sm mono text-xs overflow-x-auto whitespace-pre-wrap'
    : 'm-0 text-sm whitespace-pre-wrap font-[inherit]';
  return (
    <Card>
      <CardBody>
        <div className="font-semibold mb-2 flex items-center gap-2">
          {label} <Pill tone={changed ? 'warn' : 'neutral'}>{changed ? 'Changed' : 'Unchanged'}</Pill>
        </div>
        {changed
          ? (
            <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
              {before ? <pre className={block}>{before}</pre> : <div className="text-text-muted text-xs">None</div>}
              {after ? <pre className={block}>{after}</pre> : <div className="text-text-muted text-xs">None</div>}
            </div>
          )
          : <pre className={block}>{after}</pre>}
      </CardBody>
    </Card>
  );
}
