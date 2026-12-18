import { useSearchParams } from 'react-router-dom';
import { beaconFetch } from '@/lib/csrf';
import { ApiError } from '@/lib/api';
import { usePagedList } from '@/lib/usePagedList';
import type { ListParams } from '@/lib/paging';
import { windowOf } from '../security-audit/queries';

/** One statement Beacon ran on a data source for its own features, as the server returns it (SQL literals masked). */
export interface ExecutionLogEntry {
  id: number;
  createdTime: string;
  completedTime: string | null;
  /** 1 started, 2 succeeded, 3 failed, 4 cancelled, 5 timed out, 6 abandoned (its end was never recorded). */
  status: number | null;
  success: boolean;
  executionContext: string | null;
  dataSourceId: number | null;
  dataSourceName: string | null;
  triggeredByUserId: number | null;
  resultCount: number;
  executionTimeMs: number;
  queryText: string;
  errorMessage: string | null;
}

export const EXECUTION_STATUSES: { value: string; label: string }[] = [
  { value: '1', label: 'Started' },
  { value: '2', label: 'Succeeded' },
  { value: '3', label: 'Failed' },
  { value: '4', label: 'Cancelled' },
  { value: '5', label: 'Timed out' },
  { value: '6', label: 'Abandoned' },
];

/** What ran the statement, as the server names it. */
export const EXECUTION_CONTEXTS: { value: string; label: string }[] = [
  { value: 'QueryStep', label: 'Query step' },
  { value: 'QueryStepPreview', label: 'Query preview' },
  { value: 'SubscriptionStep', label: 'Subscription run' },
  { value: 'DataQualityRule', label: 'Data quality rule' },
  { value: 'ColumnValueSample', label: 'Column value sample' },
  { value: 'DocumentationEnumDiscovery', label: 'Documentation enum discovery' },
  { value: 'GoldSqlReplay', label: 'Golden SQL replay' },
];

export function contextLabel(code: string | null): string {
  if (!code) return '';
  return EXECUTION_CONTEXTS.find(x => x.value === code)?.label ?? code;
}

export interface ExecutionLogFilters extends Record<string, string> {
  from: string;
  to: string;
  dataSourceId: string;
  triggeredByUserId: string;
  status: string;
  executionContext: string;
}

const KEY = ['execution-log'] as const;

function idParam(value: string): number | undefined {
  return /^\d+$/.test(value.trim()) && Number(value) > 0 ? Number(value) : undefined;
}

/** The API parameters for the page's filters: the window as UTC times, ids and the status as numbers. */
export function executionLogParams(filters: ExecutionLogFilters): ListParams {
  const logWindow = windowOf(filters.from, filters.to);

  return {
    from: logWindow.from?.toISOString(),
    to: logWindow.to?.toISOString(),
    dataSourceId: idParam(filters.dataSourceId),
    triggeredByUserId: idParam(filters.triggeredByUserId),
    status: idParam(filters.status),
    executionContext: filters.executionContext,
  };
}

export interface ExecutionLogExport {
  blob: Blob;
  fileName: string;
  rows: number;
  truncated: boolean;
}

/**
 * The log, newest first, filtered and paged in the URL. The window is whole UTC days, so its key is stable; nothing is
 * read while the window cannot be. The server records every read, so the list is read only when it is opened or its
 * filters, sort or page change: never on a timer, on focus or on reconnect.
 */
export function useExecutionLogList(defaults: { from: string; to: string }) {
  const [searchParams] = useSearchParams();
  const logWindow = windowOf(searchParams.get('from') ?? defaults.from, searchParams.get('to') ?? defaults.to);
  const list = usePagedList<ExecutionLogEntry, ExecutionLogFilters>({
    queryKey: KEY,
    path: '/beacon/api/execution-log',
    defaultSort: { column: 'createdTime', direction: 'desc' },
    filters: {
      from: defaults.from,
      to: defaults.to,
      dataSourceId: '',
      triggeredByUserId: '',
      status: '',
      executionContext: '',
    },
    mapFilters: executionLogParams,
    enabled: logWindow.error === undefined,
    queryOptions: { refetchOnReconnect: false, refetchOnWindowFocus: false, staleTime: Infinity },
  });

  /** The window as filtered, as the server's CSV (not cached: the export is recorded too). */
  const fetchExport = async (): Promise<ExecutionLogExport> => {
    const params = executionLogParams(list.filters);
    const query = new URLSearchParams();
    for (const [name, value] of Object.entries(params)) {
      if (value !== undefined && value !== null && value !== '') {
        query.set(name, String(value));
      }
    }

    const response = await beaconFetch(`/beacon/api/execution-log/export?${query.toString()}`, { headers: { Accept: 'text/csv' } });
    if (!response.ok) {
      throw new ApiError(response.status, await response.text().catch(() => ''));
    }

    return {
      blob: await response.blob(),
      fileName: `execution-log-${list.filters.from}_${list.filters.to}.csv`,
      rows: Number(response.headers.get('X-Beacon-Rows') ?? 0),
      truncated: response.headers.get('X-Beacon-Truncated') === 'true',
    };
  };

  return { ...list, logWindow, fetchExport };
}
