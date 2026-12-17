import { useState } from 'react';
import { Link } from 'react-router-dom';
import { toast } from 'sonner';
import { AlertTriangle, Plus, Shield } from 'lucide-react';
import { PageHeader, Button, Card, Pill, SkeletonLines } from '@/components/beacon';
import { tableStyles } from '@/components/data/tableStyles';
import { cn } from '@/lib/utils';
import { Pager } from '@/components/data/Pager';
import { EmptyState } from '@/components/data/EmptyState';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import {
  scoreTone,
  useDataContractsList,
  useDataQualityOverview,
  useDeleteContract,
  type DataContractData,
  type DataQualityOverviewData,
} from './queries';
import { CreateDataContractDialog } from './CreateDataContractDialog';

export default function DataQualityPage() {
  const overviewQ = useDataQualityOverview();
  const contractsQ = useDataContractsList();
  const deleteMutation = useDeleteContract();

  const [createOpen, setCreateOpen] = useState(false);
  const [editId, setEditId] = useState<number | null>(null);
  const [deleteTarget, setDeleteTarget] = useState<DataContractData | null>(null);

  const overviews = overviewQ.items;
  const contracts = contractsQ.items;

  function handleConfirmDelete() {
    if (!deleteTarget) return;
    const name = deleteTarget.name;
    const id = deleteTarget.id;
    // No onError toast — useDeleteContract (createSimpleMutation) already toasts.
    deleteMutation.mutate(id, {
      onSuccess: () => {
        toast.success(`Deleted contract "${name}".`);
        setDeleteTarget(null);
      },
    });
  }

  return (
    <div className="flex flex-col gap-5 p-7">
      <PageHeader
        icon={Shield}
        title="Data quality"
        count={contractsQ.data ? contractsQ.tableProps.paging.totalCount : undefined}
        description="Monitor data quality across data sources with automated contracts and checks."
        actions={
          <Button variant="primary" type="button" onClick={() => setCreateOpen(true)} icon={<Plus />}>
            New contract
          </Button>
        }
      />

      {overviewQ.isLoading && <SkeletonLines lines={2} label="Loading overview" />}
      {overviewQ.isError && (
        <EmptyState
          icon={<AlertTriangle size={20} />}
          title="Failed to load overview"
          description={overviewQ.error instanceof Error ? overviewQ.error.message : 'Unknown error'}
          action={
            <Button variant="primary" onClick={() => overviewQ.refetch()}>
              Retry
            </Button>
          }
        />
      )}
      {overviews.length > 0 && (
        <div className="grid gap-3 grid-cols-[repeat(auto-fill,minmax(260px,1fr))]">
          {overviews.map(o => (
            <OverviewCard key={o.dataSourceId} overview={o} />
          ))}
        </div>
      )}
      {overviewQ.tableProps.paging.pageCount > 1 && <Pager {...overviewQ.tableProps.paging} />}

      <h2 className="text-lg font-semibold mt-2 mb-0">Contracts</h2>

      {contractsQ.isLoading && <SkeletonLines lines={3} label="Loading contracts" />}
      {contractsQ.isError && (
        <EmptyState
          icon={<AlertTriangle size={20} />}
          title="Failed to load contracts"
          description={contractsQ.error instanceof Error ? contractsQ.error.message : 'Unknown error'}
          action={
            <Button variant="primary" onClick={() => contractsQ.refetch()}>
              Retry
            </Button>
          }
        />
      )}
      {!contractsQ.isLoading && !contractsQ.isError && contracts.length === 0 && (
        <EmptyState
          title="No contracts yet"
          description="Create a contract to start monitoring data quality on a table."
        />
      )}
      {contracts.length > 0 && (
        <Card className="overflow-hidden">
          <table className={tableStyles.table}>
            <thead>
              <tr className={tableStyles.headRow}>
                <th scope="col" className={tableStyles.headCell}>Name</th>
                <th scope="col" className={tableStyles.headCell}>Table</th>
                <th scope="col" className={tableStyles.headCell}>Data source</th>
                <th scope="col" className={tableStyles.headCell}>Score</th>
                <th scope="col" className={tableStyles.headCell}>Status</th>
                <th scope="col" className={tableStyles.headCell}>Schedule</th>
                <th scope="col" className={cn(tableStyles.headCell, 'w-px')}>Actions</th>
              </tr>
            </thead>
            <tbody>
              {contracts.map(c => (
                <tr key={c.id} className={tableStyles.row}>
                  <td className={tableStyles.cell}>
                    <Link to={`/data-quality/${c.id}`} className="text-brand-600 dark:text-brand-300 hover:underline">{c.name}</Link>
                  </td>
                  <td className={cn(tableStyles.cell, 'text-text-muted')}>{c.schemaName}.{c.tableName}</td>
                  <td className={tableStyles.cell}>{c.dataSourceName}</td>
                  <td className={tableStyles.cell}>
                    {c.latestScore === null ? (
                      <span className="text-text-muted">Not evaluated</span>
                    ) : (
                      <Pill tone={scoreTone(c.latestScore)}>{c.latestScore.toFixed(0)}%</Pill>
                    )}
                  </td>
                  <td className={tableStyles.cell}>
                    <div className="flex flex-wrap gap-1.5">
                      <Pill tone={c.isEnabled ? 'ok' : 'neutral'}>
                        {c.isEnabled ? 'Active' : 'Disabled'}
                      </Pill>
                      {c.ownerNotAuthorized && (
                        <Pill tone="warn" title="Scheduled evaluations are skipped: the owner may no longer run this contract">
                          Owner not authorized
                        </Pill>
                      )}
                    </div>
                  </td>
                  <td className={tableStyles.cell}><code className="mono text-xs">{c.cronExpression}</code></td>
                  <td className={tableStyles.cell}>
                    <div className="flex gap-1.5">
                      <Link to={`/data-quality/${c.id}`}>
                        <Button variant="ghost" size="sm">View</Button>
                      </Link>
                      <Button variant="ghost" size="sm" type="button" onClick={() => setEditId(c.id)}>Edit</Button>
                      <Button variant="ghost" size="sm" type="button" onClick={() => setDeleteTarget(c)}>Delete</Button>
                    </div>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
          <Pager {...contractsQ.tableProps.paging} className="border-t border-border" />
        </Card>
      )}

      {createOpen && (
        <CreateDataContractDialog
          editContractId={null}
          onClose={success => {
            setCreateOpen(false);
            if (success) toast.success('Contract created.');
          }}
        />
      )}
      {editId !== null && (
        <CreateDataContractDialog
          editContractId={editId}
          onClose={success => {
            setEditId(null);
            if (success) toast.success('Contract updated.');
          }}
        />
      )}
      <ConfirmDialog
        open={deleteTarget !== null}
        title="Delete contract"
        message={
          deleteTarget
            ? `Delete "${deleteTarget.name}"? This cannot be undone.`
            : ''
        }
        confirmLabel="Delete"
        destructive
        busy={deleteMutation.isPending}
        onConfirm={handleConfirmDelete}
        onCancel={() => setDeleteTarget(null)}
      />
    </div>
  );
}

function OverviewCard({ overview: o }: { overview: DataQualityOverviewData }) {
  return (
    <Card className="p-3.5">
      <div className="flex items-center justify-between gap-2">
        <strong>{o.dataSourceName}</strong>
        <Pill tone={scoreTone(o.averageScore)}>{o.averageScore.toFixed(0)}%</Pill>
      </div>
      <div className="flex gap-4 mt-2.5">
        <Stat label="Healthy" value={o.healthyTables} tone="ok" />
        <Stat label="Degrading" value={o.degradingTables} tone="crit" />
        <Stat label="Contracts" value={o.activeContracts} />
        {o.ownerNotAuthorizedContracts > 0 && (
          <Stat label="Skipped (owner)" value={o.ownerNotAuthorizedContracts} tone="warn" />
        )}
      </div>
      {o.tableScores.length > 0 && (
        <>
          <hr className="my-2.5 border-0 border-t border-border" />
          <div className="flex flex-col gap-1">
            {o.tableScores.slice(0, 5).map((s, i) => (
              <div key={i} className="flex justify-between text-[13px]">
                <span className="text-text-muted">{s.schemaName}.{s.tableName}</span>
                <Pill tone={scoreTone(s.score)}>{s.score.toFixed(0)}%</Pill>
              </div>
            ))}
          </div>
        </>
      )}
    </Card>
  );
}

function Stat({ label, value, tone }: { label: string; value: number; tone?: 'ok' | 'warn' | 'crit' }) {
  const color =
    tone === 'ok' ? 'text-ok' : tone === 'warn' ? 'text-warn' : tone === 'crit' ? 'text-crit' : 'text-text';
  return (
    <div>
      <div className={`font-bold text-lg ${color}`}>{value}</div>
      <div className="text-text-muted text-[11px]">{label}</div>
    </div>
  );
}
