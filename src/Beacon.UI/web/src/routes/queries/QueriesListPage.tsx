import { useCallback, useEffect, useMemo, useRef, useState, type KeyboardEvent, type MouseEvent } from 'react';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import { AlertTriangle, FolderInput, Layers, Plus, Search, SearchX } from 'lucide-react';
import { Button, Input, PageHeader, Pill } from '@/components/beacon';
import { DataTable, type Column } from '@/components/data/DataTable';
import { EmptyState } from '@/components/data/EmptyState';
import { useShellMode } from '@/components/layout/shell';
import { formatDateTime, formatDuration, formatNumber, formatRelativeTime } from '@/lib/format';
import { useSearchFilter } from '@/lib/usePagedList';
import { cn } from '@/lib/utils';
import { useQueriesList, type QueryListItem } from './queries';
import { QueryPeek, listedDataSources } from './parts/QueryPeek';
import { RunStrip } from './parts/RunStrip';
import { MoveQueryDialog } from '../query-folders/MoveQueryDialog';

/** The search parameter that holds the previewed query's id, so the preview survives a reload and Back closes it. */
const PEEK_PARAM = 'peek';

const GRID_FULL =
  'minmax(0,2.4fr) minmax(0,1.3fr) 90px minmax(0,0.9fr) minmax(0,1fr) minmax(0,0.9fr) minmax(0,1.2fr)';
/** With the preview beside the table: subscriptions and folder are in the preview. */
const GRID_WITH_PEEK = 'minmax(0,2fr) minmax(0,1.2fr) 90px minmax(0,0.9fr) minmax(0,1fr)';

/** The row opens the preview on Enter and Space; a control inside the row keeps the keys it acts on. */
function keepKeysFromRow(keys: string[]) {
  return (e: KeyboardEvent) => {
    if (keys.includes(e.key)) {
      e.stopPropagation();
    }
  };
}

const linkKeys = keepKeysFromRow(['Enter']);
const buttonKeys = keepKeysFromRow(['Enter', ' ']);

function parsePeek(value: string | null): number | null {
  return value != null && /^\d+$/.test(value) ? Number(value) : null;
}

function rowOf(container: HTMLElement | null, queryId: number): HTMLElement | null {
  return container?.querySelector(`[data-query-id="${queryId}"]`)?.closest<HTMLElement>('[role="row"]') ?? null;
}

function buildColumns(withPeek: boolean): Column<QueryListItem>[] {
  const columns: Column<QueryListItem>[] = [
    {
      key: 'name',
      header: 'Name',
      sortKey: 'name',
      render: q => (
        <div data-query-id={q.queryId} className="min-w-0">
          <div className="flex min-w-0 items-center gap-1.5">
            <Link
              to={`/queries/${q.queryId}`}
              onKeyDown={linkKeys}
              className="min-w-0 truncate rounded-xs font-medium text-text hover:underline"
            >
              {q.name}
            </Link>
            {q.aiActorName && (
              <Pill tone="info" className="shrink-0" title="Managed by an AI actor">
                {q.aiActorName}
              </Pill>
            )}
          </div>
          {q.description && <div className="mt-0.5 truncate text-xs text-text-muted">{q.description}</div>}
        </div>
      ),
    },
    {
      key: 'source',
      header: 'Source',
      render: q => <SourceCell query={q} />,
    },
    {
      key: 'runs',
      header: 'Runs',
      render: q => <RunStrip runs={q.recentRuns} />,
    },
    {
      key: 'average',
      header: 'Average time',
      align: 'right',
      render: q => formatDuration(q.averageExecutionMs),
    },
    {
      key: 'lastRun',
      header: 'Last run',
      render: q =>
        q.lastRunTime ? (
          <time dateTime={q.lastRunTime} title={formatDateTime(q.lastRunTime)} className="block truncate">
            {formatRelativeTime(q.lastRunTime)}
          </time>
        ) : (
          <span className="text-text-muted">Never</span>
        ),
    },
  ];
  if (withPeek) {
    return columns;
  }

  return [
    ...columns,
    {
      key: 'subs',
      header: 'Subscriptions',
      sortKey: 'subscriptionsCount',
      align: 'right',
      render: q => formatNumber(q.subscriptionsCount),
    },
    {
      key: 'folder',
      header: 'Folder',
      render: q =>
        q.folderPath ? (
          <span className="block truncate" title={q.folderPath}>
            {q.folderPath}
          </span>
        ) : (
          <>
            <span aria-hidden className="text-text-muted">
              —
            </span>
            <span className="sr-only">No folder</span>
          </>
        ),
    },
  ];
}

function SourceCell({ query }: { query: QueryListItem }) {
  const names = listedDataSources(query).map(x => x.name);
  if (names.length === 0) {
    return (
      <>
        <span aria-hidden className="text-text-muted">
          —
        </span>
        <span className="sr-only">No data source</span>
      </>
    );
  }

  const [first, ...rest] = names;
  return (
    <span className="flex min-w-0 items-center gap-1" title={names.join(', ')}>
      <span className="min-w-0 truncate">{first}</span>
      {rest.length > 0 && (
        <>
          <span aria-hidden className="shrink-0 text-text-muted">
            +{rest.length}
          </span>
          <span className="sr-only">and {rest.join(', ')}</span>
        </>
      )}
    </span>
  );
}

export default function QueriesListPage() {
  const navigate = useNavigate();
  const list = useQueriesList();
  const { data, items, isError, error, refetch } = list;
  const [search, setSearch] = useSearchFilter(list.filters.searchTerm, value => list.setFilter('searchTerm', value));
  const [moving, setMoving] = useState<QueryListItem | null>(null);
  const [searchParams, setSearchParams] = useSearchParams();
  const peekId = parsePeek(searchParams.get(PEEK_PARAM));
  const peekMode = useShellMode() === 'full' ? 'side' : 'drawer';
  const sidePeek = peekId != null && peekMode === 'side' && !isError;
  const [focusRequest, setFocusRequest] = useState(0);
  const tableRef = useRef<HTMLDivElement>(null);
  const columns = useMemo(() => buildColumns(sidePeek), [sidePeek]);
  const filtered = list.filters.searchTerm !== '';
  const peekQuery = peekId == null ? undefined : items.find(x => x.queryId === peekId);

  // Opening from a closed preview adds a history entry, so Back closes it; moving between queries replaces it.
  const openPeek = (query: QueryListItem) => {
    setFocusRequest(x => x + 1);
    setSearchParams(
      previous => {
        const next = new URLSearchParams(previous);
        next.set(PEEK_PARAM, String(query.queryId));
        return next;
      },
      { replace: peekId != null },
    );
  };

  const closePeek = useCallback(
    () =>
      setSearchParams(
        previous => {
          const next = new URLSearchParams(previous);
          next.delete(PEEK_PARAM);
          return next;
        },
        { replace: true },
      ),
    [setSearchParams],
  );

  // Closed (close button, Escape, Back) while focus was in the preview: give it back to the row it showed.
  const previousPeek = useRef(peekId);
  useEffect(() => {
    const previous = previousPeek.current;
    previousPeek.current = peekId;
    if (previous == null || peekId != null) {
      return;
    }
    const active = document.activeElement;
    if (active == null || active === document.body) {
      rowOf(tableRef.current, previous)?.focus();
    }
  }, [peekId]);

  const clearFilters = () => {
    setSearch('');
    list.resetFilters();
  };

  // Double-clicking a row opens the query's page; its name is the link for everyone else.
  const onTableDoubleClick = (e: MouseEvent<HTMLDivElement>) => {
    const target = e.target as HTMLElement;
    if (target.closest('button, a, input, select, textarea, [role="button"]')) {
      return;
    }
    const id = target.closest('[role="row"]')?.querySelector<HTMLElement>('[data-query-id]')?.dataset.queryId;
    if (id) {
      void navigate(`/queries/${id}`);
    }
  };

  const newQuery = (
    <Link to="/queries/new">
      <Button variant="primary" icon={<Plus />}>
        New query
      </Button>
    </Link>
  );

  return (
    <div className="flex flex-col gap-5 p-7">
      <PageHeader
        icon={Search}
        title="Queries"
        count={data?.totalCount}
        description="Saved SQL that subscriptions, AI actors and MCP tools run."
        actions={newQuery}
      />

      <div className="flex flex-wrap items-center gap-2">
        <div className="relative w-full max-w-[360px]">
          <Search
            aria-hidden
            className="pointer-events-none absolute left-2.5 top-1/2 size-3.5 -translate-y-1/2 text-text-subtle"
          />
          <Input
            type="search"
            aria-label="Search queries by name"
            value={search}
            onChange={e => setSearch(e.target.value)}
            placeholder="Search queries by name…"
            className="pl-8"
          />
        </div>
      </div>

      {isError ? (
        <EmptyState
          icon={<AlertTriangle size={20} />}
          title="Failed to load queries"
          description={error instanceof Error ? error.message : 'Unknown error'}
          action={
            <Button variant="primary" onClick={() => refetch()}>
              Retry
            </Button>
          }
        />
      ) : (
        <div className={cn('grid items-start gap-3', sidePeek && 'grid-cols-[minmax(0,1fr)_360px]')}>
          <div ref={tableRef} className="min-w-0" onDoubleClick={onTableDoubleClick}>
            <DataTable
              columns={columns}
              rows={items}
              rowKey={q => q.queryId}
              {...list.tableProps}
              gridTemplate={sidePeek ? GRID_WITH_PEEK : GRID_FULL}
              onRowClick={openPeek}
              isSelected={q => q.queryId === peekId}
              rowActions={q => (
                <Button
                  variant="ghost"
                  aria-label={`Move ${q.name} to a folder`}
                  title="Move to folder"
                  icon={<FolderInput />}
                  onKeyDown={buttonKeys}
                  onClick={e => {
                    e.stopPropagation();
                    setMoving(q);
                  }}
                />
              )}
              ariaLabel="Saved queries"
              empty={
                filtered ? (
                  <EmptyState
                    icon={<SearchX size={20} />}
                    title="No queries match these filters"
                    action={<Button onClick={clearFilters}>Clear filters</Button>}
                  />
                ) : (
                  <EmptyState icon={<Layers size={20} />} title="No saved queries yet" action={newQuery} />
                )
              }
            />
          </div>
          {peekId != null && (
            <QueryPeek
              queryId={peekId}
              query={peekQuery}
              loading={list.isPending || (list.isPlaceholderData && peekQuery == null)}
              mode={peekMode}
              focusRequest={focusRequest}
              onClose={closePeek}
            />
          )}
        </div>
      )}

      <MoveQueryDialog open={moving != null} query={moving} onClose={() => setMoving(null)} />
    </div>
  );
}
