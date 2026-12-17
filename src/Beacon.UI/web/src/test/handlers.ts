import { http, HttpResponse } from 'msw';
import { AiProvider } from '@/lib/enums';
import { permissionsHandler } from './permissions';

/**
 * Default MSW handlers for component tests. Override per-test with
 * `mswServer.use(...)` from vitest.setup.ts.
 */
export const handlers = [
  // A signed-in Editor: pages ask who the user is and what they may do (permissions, see ./permissions).
  http.get('*/beacon/api/auth/me', () =>
    HttpResponse.json({
      userId: 'u1',
      userName: 'tester',
      displayName: 'Tester',
      email: null,
      isAuthenticated: true,
      roles: ['Editor'],
      realtimeEnabled: false,
      externalLogin: null,
    }),
  ),
  // A user with a role can read and write, and holds no functional permission.
  permissionsHandler(),
  // Every LLM provider installed (as in the sample host); Bedrock authenticates without an API key.
  http.get('*/beacon/api/admin-settings/llm-providers', () =>
    HttpResponse.json({
      aiEnabled: true,
      providers: [
        { provider: AiProvider.OpenAI, requiresApiKey: true },
        { provider: AiProvider.Claude, requiresApiKey: true },
        { provider: AiProvider.AzureOpenAI, requiresApiKey: true },
        { provider: AiProvider.Bedrock, requiresApiKey: false },
      ],
    }),
  ),
  // No MCP setting pinned by the deployment unless a test says so.
  http.get('*/beacon/api/mcp/settings/locks', () => HttpResponse.json({ lockedFields: [] })),
  // No token caller configured unless a test says so.
  // No grants configured or stored unless a test says so; the caller is an Admin.
  http.get('*/beacon/api/mcp/settings/callers/grants', () =>
    HttpResponse.json({
      canEdit: true,
      manageMembership: 'Off',
      configured: { groupProjects: [], accessMappings: [] },
      stored: { groupProjects: [], accessMappings: [] },
    }),
  ),
  http.put('*/beacon/api/mcp/settings/callers/grants', () => new HttpResponse(null, { status: 204 })),
  http.get('*/beacon/api/mcp/settings/callers', () => HttpResponse.json({ inEffect: true })),
  // Every built-in MCP tool served (as in the full Beacon); the MCP gateway serves the document tools only.
  http.get('*/beacon/api/mcp/tools', () =>
    HttpResponse.json({
      toolNames: ['get_context', 'ask', 'query', 'get_documentation', 'search', 'feedback', 'dry_run', 'get_query_context'],
    }),
  ),
  // Match any origin so we don't have to mirror jsdom's default (currently 'http://localhost:3000').
  http.get('*/beacon/api/projects', () =>
    HttpResponse.json({
      totalCount: 2,
      pageCount: 1,
      items: [
        {
          id: 1,
          name: 'Acme Analytics',
          description: 'Sample project',
          dataSourceCount: 3,
          repositoryCount: 1,
          lastScanAt: '2026-05-01T10:00:00Z',
          createdAt: '2026-04-01T10:00:00Z',
        },
        {
          id: 2,
          name: 'Beta Pipeline',
          description: null,
          dataSourceCount: 1,
          repositoryCount: 0,
          lastScanAt: null,
          createdAt: '2026-04-15T10:00:00Z',
        },
      ],
    })
  ),
  // No AI actor plan waits for a decision unless a test says so (the actor detail page and the navigation badge ask).
  http.get('*/beacon/api/ai-actors/:id/pending-plans', () => HttpResponse.json({ plans: [] })),
  http.get('*/beacon/api/ai-actors/pending-plans/count', () => HttpResponse.json({ count: 0 })),
];
