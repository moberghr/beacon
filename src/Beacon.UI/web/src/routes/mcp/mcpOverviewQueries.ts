import { useQuery } from '@tanstack/react-query';
import { apiResult, beaconApi } from '@/api/client';
import { unwrap } from '@/lib/api';
import { usePagedList } from '@/lib/usePagedList';

export interface McpBuiltInTool {
  name: string;
  /** The title an MCP client shows for the tool. */
  title: string;
}

export interface McpOverview {
  /** The built-in tools this host's MCP server registered; a tool the host left out is not listed. */
  builtInTools: McpBuiltInTool[];
  /** Above this many saved-query tools, agents get search_saved_queries and run_saved_query instead of one tool each. */
  savedQueryNamedToolLimit: number;
}

/** A saved query exposed as an MCP tool, among the queries the user reads. */
export interface McpSavedQueryTool {
  queryId: number;
  name: string;
  /** The tool as an MCP client names it (`q_<name>`). */
  toolName: string;
  description: string | null;
  /** Whether the query's active version is an approved one; without it the server does not serve the tool. */
  hasRunnableVersion: boolean;
}

export const MCP_OVERVIEW_KEY = ['mcp', 'overview'] as const;

export function useMcpOverview() {
  return useQuery({
    queryKey: MCP_OVERVIEW_KEY,
    queryFn: async () => unwrap<McpOverview>(await apiResult(beaconApi().GET('/beacon/api/mcp/overview'))),
  });
}

/**
 * The exposed saved queries, server-paged, by tool name (`queries*` in the URL). The `projectId` filter keeps the
 * queries that project holds: every data source the active version reads is linked to it.
 */
export function useMcpSavedQueryTools(enabled = true) {
  return usePagedList<McpSavedQueryTool, { projectId: string }>({
    enabled,
    queryKey: [...MCP_OVERVIEW_KEY, 'saved-queries'],
    path: '/beacon/api/mcp/overview/saved-queries',
    defaultSort: { column: 'toolName', direction: 'asc' },
    filters: { projectId: '' },
    urlPrefix: 'queries',
  });
}
