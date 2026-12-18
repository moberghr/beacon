import { useState } from 'react';
import { useNavigate, useParams } from 'react-router-dom';
import { AlertTriangle, ChevronRight, GitCompareArrows, Layers, Search } from 'lucide-react';
import { Button, PageHeader, Pill } from '@/components/beacon';
import { QueryVersionStatus } from '@/lib/enums';
import { DataTable, type Column } from '@/components/data/DataTable';
import { EmptyState } from '@/components/data/EmptyState';
import { formatDateTime, formatNumber } from '@/lib/format';
import { QUERY_VERSION_STATUS_LABEL, useQueryVersionsList, type QueryVersionSummary } from './queries';

const VERSION_COLUMNS: Column<QueryVersionSummary>[] = [
  {
    key: 'version',
    header: 'Version',
    render: v => <span className="mono">v{v.versionNumber ?? '—'}</span>,
  },
  {
    key: 'name',
    header: 'Name',
    render: v => (
      <div>
        <div className="font-semibold text-text">{v.name ?? '—'}</div>
        {v.label && <div className="text-xs text-text-muted mt-0.5">{v.label}</div>}
      </div>
    ),
  },
  {
    key: 'status',
    header: 'Status',
    render: v =>
      v.status != null ? (
        <Pill tone={v.status === QueryVersionStatus.Active ? 'ok' : v.status === QueryVersionStatus.PendingApproval ? 'warn' : 'neutral'}>
          {QUERY_VERSION_STATUS_LABEL[v.status] ?? `status ${v.status}`}
        </Pill>
      ) : (
        '—'
      ),
  },
  {
    key: 'steps',
    header: 'Steps',
    render: v => formatNumber(v.stepCount ?? 0),
  },
  {
    key: 'source',
    header: 'Source',
    render: v => <span className="text-text-muted">{v.changeSource ?? '—'}</span>,
  },
  {
    key: 'author',
    header: 'By',
    render: v => <span className="text-text-muted">{v.createdByUserName ?? '—'}</span>,
  },
  {
    key: 'created',
    header: 'Created',
    render: v => (
      <span className="text-text-muted">{v.createdTime ? formatDateTime(v.createdTime) : '—'}</span>
    ),
  },
  {
    key: 'chevron',
    header: '',
    render: () => <ChevronRight size={14} className="text-text-muted" />,
  },
];

const GRID_TEMPLATE = '36px 0.6fr 2fr 1fr 0.6fr 1fr 1.2fr 1.4fr 28px';

/** A version chosen for the comparison; kept by id so the choice survives paging and sorting. */
interface PickedVersion {
  id: number;
  versionNumber: number;
}

export default function QueryVersionsPage() {
  const { id } = useParams();
  const navigate = useNavigate();
  const queryId = id ? Number.parseInt(id, 10) : Number.NaN;
  const list = useQueryVersionsList(queryId);
  const { data, isError, error } = list;
  const [picked, setPicked] = useState<PickedVersion[]>([]);

  const toggle = (version: QueryVersionSummary) => {
    setPicked(previous =>
      previous.some(x => x.id === version.id)
        ? previous.filter(x => x.id !== version.id)
        : [...previous, { id: version.id, versionNumber: version.versionNumber }],
    );
  };

  const columns: Column<QueryVersionSummary>[] = [
    {
      key: 'pick',
      header: <span className="sr-only">Compare</span>,
      render: v => {
        const checked = picked.some(x => x.id === v.id);
        return (
          <input
            type="checkbox"
            aria-label={`Compare version ${v.versionNumber}`}
            checked={checked}
            disabled={!checked && picked.length >= 2}
            onChange={() => toggle(v)}
          />
        );
      },
    },
    ...VERSION_COLUMNS,
  ];

  // The older version on the left, whatever the order they were ticked in.
  const compare = () => {
    const [older, newer] = picked.toSorted((x, y) => x.versionNumber - y.versionNumber);
    void navigate(`/queries/${queryId}/versions/compare?a=${older.id}&b=${newer.id}`);
  };

  if (Number.isNaN(queryId)) {
    return (
      <div className="flex flex-col gap-5 p-7">
        <PageHeader icon={Search} title="Versions" parent={{ label: 'Queries', to: '/queries' }} />
        <EmptyState icon={<AlertTriangle size={20} />} title="Invalid query id" description={String(id)} />
      </div>
    );
  }

  const versions = list.items;

  return (
    <div className="flex flex-col gap-5 p-7">
      <PageHeader
        icon={Search}
        title="Versions"
        parent={[{ label: 'Queries', to: '/queries' }, { label: `Query #${queryId}`, to: `/queries/${queryId}` }]}
        count={data?.totalCount}
        description="Every saved version of the query. Tick two to compare them."
        actions={
          <div className="flex items-center gap-2">
            {picked.length > 0 && (
              <span className="text-xs text-text-muted">
                {picked.map(x => `v${x.versionNumber}`).join(' and ')} chosen
              </span>
            )}
            {picked.length > 0 && <Button onClick={() => setPicked([])}>Clear</Button>}
            <Button variant="primary" icon={<GitCompareArrows />} onClick={compare} disabled={picked.length !== 2}>
              Compare
            </Button>
          </div>
        }
      />

      {isError && (
        <EmptyState
          icon={<AlertTriangle size={20} />}
          title="Failed to load versions"
          description={error instanceof Error ? error.message : 'Unknown error'}
        />
      )}

      {!isError && (
        <DataTable
          columns={columns}
          rows={versions}
          {...list.tableProps}
          rowKey={v => v.id}
          gridTemplate={GRID_TEMPLATE}
          onRowClick={v => navigate(`/queries/${queryId}/versions/${v.id}`)}
          empty={
            <EmptyState
              icon={<Layers size={20} />}
              title="No versions yet"
              description="Versions appear when the query is edited."
            />
          }
        />
      )}
    </div>
  );
}
