import { useMemo, useState } from 'react';
import { AlertTriangle, Download, Eye, RotateCcw, TerminalSquare } from 'lucide-react';
import { toast } from 'sonner';
import { DataTable, type Column } from '@/components/data/DataTable';
import { EmptyState } from '@/components/data/EmptyState';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { Dialog } from '@/components/ui/Dialog';
import { Banner, Button, Card, CardActions, CardBody, CardHead, CardSub, CardTitle, Field, Input, PageHeader, Pill, Select } from '@/components/beacon';
import { useAccess } from '@/auth/useAuth';
import { useRequirePermission } from '@/auth/useRequirePermission';
import { describeError } from '@/lib/api';
import { formatDateTimeSeconds, formatNumber } from '@/lib/format';
import { useSearchFilter } from '@/lib/usePagedList';
import { MAX_WINDOW_DAYS, defaultWindow } from '../security-audit/queries';
import { EXECUTION_CONTEXTS, EXECUTION_STATUSES, contextLabel, useExecutionLogList, type ExecutionLogEntry } from './queries';

const GRID_TEMPLATE = '1.1fr 0.8fr 1.1fr 1.2fr 2.4fr 0.6fr 0.7fr 110px';

/** For an Auditor or a SecurityAdmin (an Admin holds both); the server refuses everyone else. */
export default function ExecutionLogPage() {
  const allowed = useRequirePermission('Auditor', 'SecurityAdmin');

  if (allowed === undefined) {
    return (
      <div className="flex flex-col gap-5 p-7">
        <PageHeader icon={TerminalSquare} title="Execution log" />
      </div>
    );
  }

  if (allowed === false) {
    return null;
  }

  return <ExecutionLogView />;
}

function ExecutionLogView() {
  const defaults = useMemo(() => defaultWindow(), []);
  const list = useExecutionLogList(defaults);
  const { filters, setFilter, resetFilters, logWindow } = list;
  const isAuditor = useAccess().hasAnyPermission('Auditor');
  const [shown, setShown] = useState<ExecutionLogEntry | null>(null);
  const [confirmingExport, setConfirmingExport] = useState(false);
  const [exporting, setExporting] = useState(false);
  const [dataSourceInput, setDataSourceInput] = useSearchFilter(filters.dataSourceId, value => setFilter('dataSourceId', value));
  const [userInput, setUserInput] = useSearchFilter(filters.triggeredByUserId, value => setFilter('triggeredByUserId', value));
  const total = list.data?.totalCount ?? 0;

  async function runExport() {
    setConfirmingExport(false);
    setExporting(true);
    try {
      const result = await list.fetchExport();
      saveBlob(result.fileName, result.blob);
      if (result.truncated) {
        toast.warning(`The window holds more rows than one export carries; the first ${formatNumber(result.rows)} were exported. Narrow the window to get the rest.`);
      } else {
        toast.success(`Exported ${formatNumber(result.rows)} ${result.rows === 1 ? 'row' : 'rows'}.`);
      }
    } catch (err) {
      toast.error(describeError(err, 'The export failed'));
    } finally {
      setExporting(false);
    }
  }

  const columns: Column<ExecutionLogEntry>[] = [
    {
      key: 'time',
      sortKey: 'createdTime',
      header: 'Started',
      render: x => <span className="text-text-muted">{formatDateTimeSeconds(x.createdTime)}</span>,
    },
    { key: 'status', header: 'Status', render: x => <StatusPill status={x.status} /> },
    { key: 'context', header: 'Ran by', render: x => <span className="truncate">{contextLabel(x.executionContext)}</span> },
    {
      key: 'dataSource',
      header: 'Data source',
      render: x => x.dataSourceId != null
        ? (
          <button
            type="button"
            className="text-left text-text hover:underline truncate"
            title="Show only this data source's statements"
            onClick={() => setFilter('dataSourceId', String(x.dataSourceId))}
          >
            {x.dataSourceName ?? `Data source ${x.dataSourceId}`}
          </button>
        )
        : <span className="text-text-muted">—</span>,
    },
    { key: 'sql', header: 'SQL', render: x => <span className="mono text-xs truncate" title={x.queryText}>{x.queryText}</span> },
    { key: 'rows', header: 'Rows', align: 'right', render: x => formatNumber(x.resultCount) },
    { key: 'duration', sortKey: 'executionTimeMs', header: 'Duration', align: 'right', render: x => `${formatNumber(Math.round(x.executionTimeMs))} ms` },
    {
      key: 'actions',
      header: '',
      render: x => (
        <div className="flex justify-end">
          <Button type="button" size="sm" variant="ghost" icon={<Eye />} onClick={() => setShown(x)} aria-label={`Details of statement ${x.id}`}>
            Details
          </Button>
        </div>
      ),
    },
  ];

  return (
    <div className="flex flex-col gap-5 p-7">
      <PageHeader
        icon={TerminalSquare}
        title="Execution log"
        parent={{ label: 'Admin' }}
        description="The statements Beacon ran on data sources for its own features: query steps, previews, subscription runs, data quality rules and samples. Values in the SQL are masked. Reading and exporting the log are recorded."
      />

      <Card>
        <CardBody>
          <div className="grid gap-3 grid-cols-2 md:grid-cols-3">
            <Field label="From (UTC)" htmlFor="log-from">
              <Input id="log-from" type="date" value={filters.from} onChange={e => setFilter('from', e.target.value)} />
            </Field>
            <Field label="To (UTC)" htmlFor="log-to">
              <Input id="log-to" type="date" value={filters.to} onChange={e => setFilter('to', e.target.value)} />
            </Field>
            <Field label="Status" htmlFor="log-status">
              <Select id="log-status" value={filters.status} onChange={e => setFilter('status', e.target.value)}>
                <option value="">Any status</option>
                {EXECUTION_STATUSES.map(x => <option key={x.value} value={x.value}>{x.label}</option>)}
              </Select>
            </Field>
            <Field label="Ran by" htmlFor="log-context">
              <Select id="log-context" value={filters.executionContext} onChange={e => setFilter('executionContext', e.target.value)}>
                <option value="">Anything</option>
                {EXECUTION_CONTEXTS.map(x => <option key={x.value} value={x.value}>{x.label}</option>)}
              </Select>
            </Field>
            <Field label="Data source id" htmlFor="log-data-source">
              <Input id="log-data-source" type="number" min={1} inputMode="numeric" placeholder="any" value={dataSourceInput} onChange={e => setDataSourceInput(e.target.value)} />
            </Field>
            <Field label="Started by user id" htmlFor="log-user">
              <Input id="log-user" type="number" min={1} inputMode="numeric" placeholder="any" value={userInput} onChange={e => setUserInput(e.target.value)} />
            </Field>
          </div>
          <div className="flex items-center justify-between gap-3 mt-3">
            <span className="text-xs text-text-muted">
              The window runs over whole UTC days, at most {MAX_WINDOW_DAYS} at a time; times are shown in your time zone.
            </span>
            <Button type="button" size="sm" variant="ghost" icon={<RotateCcw />} onClick={resetFilters}>
              Reset filters
            </Button>
          </div>
        </CardBody>
      </Card>

      {logWindow.error !== undefined && (
        <Banner tone="warn" icon={<AlertTriangle />} title="The window cannot be read" sub={logWindow.error} />
      )}

      <Card>
        <CardHead>
          <CardTitle>Statements</CardTitle>
          <CardSub>{formatNumber(total)} in the window</CardSub>
          <CardActions>
            <Button
              type="button"
              size="sm"
              icon={<Download />}
              onClick={() => setConfirmingExport(true)}
              disabled={exporting || logWindow.error !== undefined || total === 0}
              title="Exporting the log is recorded"
            >
              {exporting ? 'Exporting…' : 'Export CSV'}
            </Button>
          </CardActions>
        </CardHead>
        {list.isError
          ? (
            <EmptyState
              icon={<AlertTriangle />}
              title="The execution log could not be read"
              description={list.error instanceof Error ? list.error.message : 'Unknown error'}
            />
          )
          : (
            <DataTable
              ariaLabel="Executed statements"
              columns={columns}
              rows={list.items}
              {...list.tableProps}
              rowKey={x => x.id}
              gridTemplate={GRID_TEMPLATE}
              empty={
                <EmptyState
                  icon={<TerminalSquare />}
                  title="No statements"
                  description={
                    logWindow.error !== undefined
                      ? ''
                      : isAuditor
                        ? 'Nothing ran in this window with these filters.'
                        : 'Nothing ran in this window with these filters on a data source you can read. Without the Auditor permission the log shows only those data sources.'
                  }
                />
              }
            />
          )}
      </Card>

      <ConfirmDialog
        open={confirmingExport}
        title="Export CSV"
        message="Downloads the statements of the window as filtered as an unencrypted CSV file, with the SQL's values masked. The export is recorded in the security audit."
        confirmLabel="Download"
        onConfirm={runExport}
        onCancel={() => setConfirmingExport(false)}
      />

      {shown && (
        <Dialog
          open
          onClose={() => setShown(null)}
          size="lg"
          title={`Statement ${shown.id}`}
          sub={contextLabel(shown.executionContext)}
          footer={<Button type="button" size="sm" onClick={() => setShown(null)}>Close</Button>}
        >
          <div className="flex flex-col gap-4">
            <dl className="grid grid-cols-2 gap-3 sm:grid-cols-3 m-0">
              <Fact label="Status"><StatusPill status={shown.status} /></Fact>
              <Fact label="Started">{formatDateTimeSeconds(shown.createdTime)}</Fact>
              <Fact label="Ended">{shown.completedTime ? formatDateTimeSeconds(shown.completedTime) : 'Not recorded'}</Fact>
              <Fact label="Data source">{shown.dataSourceName ?? (shown.dataSourceId != null ? `Data source ${shown.dataSourceId}` : 'None')}</Fact>
              <Fact label="Started by">{shown.triggeredByUserId != null ? `User ${shown.triggeredByUserId}` : 'Not a user'}</Fact>
              <Fact label="Rows and duration">{formatNumber(shown.resultCount)} rows, {formatNumber(Math.round(shown.executionTimeMs))} ms</Fact>
            </dl>
            <div>
              <div className="text-xs text-text-muted mb-1">SQL (values masked)</div>
              <pre className="mono text-xs whitespace-pre-wrap break-words bg-surface-2 border border-border rounded-md p-3 m-0 max-h-[320px] overflow-auto">{shown.queryText}</pre>
            </div>
            {shown.errorMessage && (
              <Banner tone="crit" icon={<AlertTriangle />} title="Error" sub={shown.errorMessage} />
            )}
          </div>
        </Dialog>
      )}
    </div>
  );
}

function Fact({ label, children }: { label: string; children: React.ReactNode }) {
  return (
    <div className="min-w-0">
      <dt className="text-xs text-text-muted">{label}</dt>
      <dd className="m-0 text-sm text-text break-words">{children}</dd>
    </div>
  );
}

function StatusPill({ status }: { status: number | null }) {
  const label = EXECUTION_STATUSES.find(x => x.value === String(status))?.label;
  if (!label) return <span className="text-text-muted">—</span>;
  const tone = status === 2 ? 'ok' : status === 3 ? 'crit' : status === 1 ? 'info' : 'warn';
  return <Pill tone={tone} title={status === 6 ? 'Its end was never recorded' : undefined}>{label}</Pill>;
}

function saveBlob(fileName: string, blob: Blob): void {
  const url = URL.createObjectURL(blob);
  const link = document.createElement('a');
  link.href = url;
  link.download = fileName;
  document.body.appendChild(link);
  link.click();
  link.remove();
  URL.revokeObjectURL(url);
}
