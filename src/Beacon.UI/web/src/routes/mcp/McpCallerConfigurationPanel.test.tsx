import { screen, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { McpCallerConfigurationPanel } from './McpCallerConfigurationPanel';
import { renderWithProviders } from '@/test/render';
import { mswServer } from '../../../vitest.setup';

const TENANT = '11111111-1111-1111-1111-111111111111';

const CONFIGURED = {
  inEffect: true,
  bearerEnabled: true,
  issuers: [`https://login.microsoftonline.com/${TENANT}/v2.0`],
  audiences: ['api://beacon'],
  allowedTenants: [TENANT],
  oidc: null,
  users: {
    enabled: true,
    requiredRoles: ['Mcp.Analyst'],
    requiredGroups: [],
    allowAnyTenantUser: false,
    projectIds: [3],
    groupProjects: [{ key: 'Mcp.Finance', projectIds: [12] }],
    accessMappings: [{ key: 'Mcp.Finance', globalRole: 'Viewer', projects: [{ projectId: '12', role: 'Editor' }] }],
    manageMembership: 'Additive',
    scope: 'Execute',
    autoProvision: true,
    defaultRoleName: 'Viewer',
    hostClaimMappings: [{ key: 'Mcp.Finance', claimTypes: ['permission'] }],
  },
  systems: [
    { name: 'aiproxy', clientId: '44444444-4444-4444-4444-444444444444', objectId: null, projectIds: [3], scope: 'Read', hostClaimTypes: ['role'] },
  ],
};

function serve(body: unknown) {
  const users = (body as typeof CONFIGURED).users;
  mswServer.use(
    http.get('*/beacon/api/mcp/settings/callers', () => HttpResponse.json(body as Record<string, unknown>)),
    // The grants route serves the same deployment entries the configuration names, and nothing stored.
    http.get('*/beacon/api/mcp/settings/callers/grants', () =>
      HttpResponse.json({
        canEdit: false,
        manageMembership: users?.manageMembership ?? 'Off',
        configured: { groupProjects: users?.groupProjects ?? [], accessMappings: users?.accessMappings ?? [] },
        stored: { groupProjects: [], accessMappings: [] },
      }),
    ),
  );
}

describe('McpCallerConfigurationPanel', () => {
  it('shows what decides a caller: tenants, user rules, mappings and systems', async () => {
    serve(CONFIGURED);
    renderWithProviders(<McpCallerConfigurationPanel />);

    const tokens = within(await screen.findByRole('region', { name: 'Tokens' }));
    expect(tokens.getByText(TENANT)).toBeInTheDocument();
    expect(tokens.getByText('api://beacon')).toBeInTheDocument();

    const users = within(screen.getByRole('region', { name: 'Users' }));
    expect(users.getByText('Mcp.Analyst')).toBeInTheDocument();
    expect(users.getByText('Yes, as Viewer')).toBeInTheDocument();
    expect(users.getByText('Additive')).toBeInTheDocument();

    const mappings = within(await screen.findByRole('region', { name: 'Access mappings' }));
    expect(mappings.getByText('Global role: Viewer')).toBeInTheDocument();
    expect(mappings.getByText('Project 12: Editor')).toBeInTheDocument();
    expect(mappings.getByText('Deployment')).toBeInTheDocument();
    expect(screen.getByText('Only an Admin can add or change stored grants.')).toBeInTheDocument();

    const systems = within(screen.getByRole('region', { name: 'Systems' }));
    expect(systems.getByText('aiproxy')).toBeInTheDocument();
    expect(systems.getByText('Scope Read')).toBeInTheDocument();
    expect(systems.getByText('Host claims: role')).toBeInTheDocument();

    expect(screen.queryByText('No tenant is allowed')).not.toBeInTheDocument();
  });

  it('warns that every token is refused while no tenant is listed', async () => {
    serve({ ...CONFIGURED, allowedTenants: [] });
    renderWithProviders(<McpCallerConfigurationPanel />);

    expect(await screen.findByText('No tenant is allowed')).toBeInTheDocument();
    expect(screen.getByText('None: every token is refused')).toBeInTheDocument();
  });

  it('shows the OpenID Connect provider in place of the tenants, without the tenant warning', async () => {
    serve({
      ...CONFIGURED,
      allowedTenants: [],
      systems: [],
      oidc: {
        authority: 'https://id.example.test/realms/main',
        requiredScopes: ['mcp'],
        allowedClientIds: ['mcp-client'],
        allowAnyClient: false,
        subjectClaim: 'sub',
        rolesClaim: 'app_roles',
        groupsClaim: null,
      },
    });
    renderWithProviders(<McpCallerConfigurationPanel />);

    const provider = within(await screen.findByRole('region', { name: 'OpenID Connect provider' }));
    expect(provider.getByText('https://id.example.test/realms/main')).toBeInTheDocument();
    expect(provider.getByText('mcp-client')).toBeInTheDocument();
    expect(provider.getByText('app_roles')).toBeInTheDocument();
    expect(provider.getByText('None: no group is read')).toBeInTheDocument();
    expect(screen.getByText('Any user of the provider')).toBeInTheDocument();
    expect(screen.queryByText('Allowed tenants')).not.toBeInTheDocument();
    expect(screen.queryByText('No tenant is allowed')).not.toBeInTheDocument();
  });

  it('says so when the mappings are configured but not applied', async () => {
    serve({ ...CONFIGURED, users: { ...CONFIGURED.users, manageMembership: 'Off' } });
    renderWithProviders(<McpCallerConfigurationPanel />);

    const mappings = within(await screen.findByRole('region', { name: 'Access mappings' }));
    expect(mappings.getByText(/Not applied/)).toBeInTheDocument();
  });

  it('says the host decides when its own mapper is registered', async () => {
    serve({ ...CONFIGURED, inEffect: false });
    renderWithProviders(<McpCallerConfigurationPanel />);

    expect(await screen.findByText('The host decides who may call MCP')).toBeInTheDocument();
  });

  it('reads a sparse answer without failing', async () => {
    serve({ inEffect: true });
    renderWithProviders(<McpCallerConfigurationPanel />);

    expect(await screen.findByText('Bearer tokens are off')).toBeInTheDocument();
    expect(screen.getByText('No system caller is configured.')).toBeInTheDocument();
  });

  it('shows a failure instead of an empty configuration', async () => {
    mswServer.use(http.get('*/beacon/api/mcp/settings/callers', () => new HttpResponse(null, { status: 500 })));
    renderWithProviders(<McpCallerConfigurationPanel />);

    expect(await screen.findByText('The caller configuration could not be loaded', undefined, { timeout: 5000 })).toBeInTheDocument();
  });
});
