import { useQuery } from '@tanstack/react-query';
import { unwrap } from '@/lib/api';
import { apiResult, beaconApi } from '@/api/client';

export interface HostToolArgument {
  name: string;
  /** Where it is sent: Route, Query, Header, Form or Body. */
  source: string;
  required: boolean;
  description: string | null;
  type: string | null;
  properties: string[];
}

export interface HostTool {
  name: string;
  toolName: string;
  description: string;
  httpMethod: string;
  route: string;
  readOnly: boolean;
  destructive: boolean;
  idempotent: boolean;
  arguments: HostToolArgument[];
  boundFromCaller: string[];
}

export interface HostToolInventory {
  projectName: string;
  catalogMode: boolean;
  namedToolLimit: number;
  writeToolsAllowed: boolean;
  tools: HostTool[];
  notExposed: string[];
}

export interface HostToolsResult {
  /** False when the host exposes no endpoint tools through this process. */
  enabled: boolean;
  inventory: HostToolInventory | null;
}

export const HOST_TOOLS_KEY = ['mcp', 'host-tools'] as const;

/** The host's endpoints exposed as MCP tools (SecurityAdmin). */
export function useHostTools() {
  return useQuery({
    queryKey: HOST_TOOLS_KEY,
    queryFn: async (): Promise<HostToolsResult> => unwrap<HostToolsResult>(await apiResult(beaconApi().GET('/beacon/api/mcp/host-tools'))),
  });
}
