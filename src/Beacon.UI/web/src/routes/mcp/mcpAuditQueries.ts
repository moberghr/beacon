import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { beaconApi, apiResult } from '@/api/client';
import { unwrap } from '@/lib/api';
import { usePagedList } from '@/lib/usePagedList';
import { windowOf } from '../security-audit/queries';
import type { GetMcpAuditLogsResult, McpAuditLogItem as GeneratedMcpAuditLogItem } from '@/api/generated/beacon-api';

/** The generated row plus the fields the server added since (not in the generated client until it is regenerated). */
export type McpAuditLogItem = GeneratedMcpAuditLogItem & {
  projectName?: string | null;
  userLabel?: string | null;
  callerName?: string | null;
  clientName?: string | null;
  clientVersion?: string | null;
  httpStatusCode?: number | null;
  responseBytes?: number | null;
};

export interface McpAuditFilters extends Record<string, string> {
  from: string;
  to: string;
  tool: string;
  projectId: string;
  userId: string;
  callerHash: string;
}

/** The columns the page shows; the export carries no more (no parameters, no statement SQL, no trace ids). */
export function toExportRow(x: McpAuditLogItem) {
  return {
    createdTime: x.createdTime,
    tool: x.tool,
    projectId: x.projectId,
    projectName: x.projectName ?? null,
    callerKind: x.callerKind,
    callerHash: x.callerHash,
    callerName: x.callerName ?? null,
    clientName: x.clientName ?? null,
    clientVersion: x.clientVersion ?? null,
    userId: x.userId,
    userLabel: x.userLabel ?? null,
    executionTimeMs: x.executionTimeMs,
    resultRowCount: x.resultRowCount,
    httpStatusCode: x.httpStatusCode ?? null,
    responseBytes: x.responseBytes ?? null,
    errorMessage: x.errorMessage,
  };
}

const KEY = ['mcp-audit'] as const;
const PAGE_SIZE = 50;

/** A positive whole number typed into an id filter; anything else filters nothing. */
function idParam(value: string): number | undefined {
  return /^\d+$/.test(value.trim()) && Number(value) > 0 ? Number(value) : undefined;
}

/**
 * The MCP audit trail, newest first, over a window of whole UTC days. Page and filters live in the URL (as every grid's do);
 * the request is held back while the window cannot be read. The server pages from 1 and answers no page count, so the
 * pager is derived from the total.
 */
export function useMcpAuditList(defaults: { from: string; to: string }) {
  const list = usePagedList<McpAuditLogItem, McpAuditFilters>({
    queryKey: KEY,
    path: '/beacon/api/mcp/audit',
    pageSize: PAGE_SIZE,
    filters: { from: defaults.from, to: defaults.to, tool: '', projectId: '', userId: '', callerHash: '' },
    enabled: false,
  });
  const { filters, page } = list;
  const auditWindow = windowOf(filters.from, filters.to);

  const query = useQuery<GetMcpAuditLogsResult>({
    queryKey: [...KEY, 'rows', filters, page],
    queryFn: async () =>
      unwrap<GetMcpAuditLogsResult>(
        await apiResult(beaconApi().GET('/beacon/api/mcp/audit', { params: { query: { from: auditWindow.from!.toISOString(), to: auditWindow.to!.toISOString(), projectId: idParam(filters.projectId), tool: filters.tool.trim() || undefined, callerHash: filters.callerHash.trim() || undefined, userId: idParam(filters.userId), page: page + 1, pageSize: PAGE_SIZE } } })),
      ),
    placeholderData: keepPreviousData,
    enabled: auditWindow.error === undefined,
  });

  const totalCount = query.data?.totalCount ?? 0;

  /** One page of the window as filtered, for the export download (not cached: every read is audited). */
  const fetchExportPage = async (exportPage: number, exportPageSize: number) => {
    const result = unwrap<GetMcpAuditLogsResult>(
      await apiResult(beaconApi().GET('/beacon/api/mcp/audit', { params: { query: { from: auditWindow.from!.toISOString(), to: auditWindow.to!.toISOString(), projectId: idParam(filters.projectId), tool: filters.tool.trim() || undefined, callerHash: filters.callerHash.trim() || undefined, userId: idParam(filters.userId), page: exportPage, pageSize: exportPageSize } } })),
    );
    return { totalCount: result.totalCount, items: result.items.map(toExportRow) };
  };

  return {
    filters,
    setFilter: list.setFilter,
    resetFilters: list.resetFilters,
    auditWindow,
    fetchExportPage,
    items: query.data?.items ?? [],
    totalCount,
    isLoading: query.isLoading,
    isError: query.isError,
    error: query.error,
    paging: {
      page,
      pageSize: PAGE_SIZE,
      pageCount: Math.ceil(totalCount / PAGE_SIZE),
      totalCount,
      onPageChange: list.setPage,
    },
    loading: query.isFetching,
  };
}
