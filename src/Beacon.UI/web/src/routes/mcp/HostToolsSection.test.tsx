import { describe, expect, it } from 'vitest';
import { http, HttpResponse } from 'msw';
import { fireEvent, screen } from '@testing-library/react';
import { mswServer } from '../../../vitest.setup';
import { renderWithProviders } from '@/test/render';
import { HostToolsSection } from './HostToolsSection';

const inventory = {
  projectName: 'Netgiro',
  catalogMode: true,
  namedToolLimit: 20,
  writeToolsAllowed: false,
  tools: [
    {
      name: 'customer_overview',
      toolName: 'api_customer_overview',
      description: 'Status and limits of one customer.\nRead-only host endpoint GET /customers/{id}.',
      httpMethod: 'GET',
      route: '/customers/{id}',
      readOnly: true,
      destructive: false,
      idempotent: true,
      arguments: [
        { name: 'id', source: 'Route', required: true, description: 'The customer id.', type: 'integer', properties: [] },
      ],
      boundFromCaller: [],
    },
    {
      name: 'login_attempts',
      toolName: 'api_login_attempts',
      description: 'Sign-in attempts of one customer.',
      httpMethod: 'POST',
      route: '/logins/search',
      readOnly: true,
      destructive: false,
      idempotent: true,
      arguments: [
        { name: 'request', source: 'Body', required: true, description: null, type: 'object', properties: ['UserId', 'Page', 'PageSize'] },
      ],
      boundFromCaller: [],
    },
  ],
  notExposed: ['GET /internal/report [report]: a file response cannot be a tool.'],
};

describe('HostToolsSection', () => {
  it('lists the tools, their mode and the endpoints that are not exposed', async () => {
    mswServer.use(http.get('*/beacon/api/mcp/host-tools', () => HttpResponse.json({ enabled: true, inventory })));

    renderWithProviders(<HostToolsSection />);

    expect(await screen.findByText('api_customer_overview')).toBeInTheDocument();
    expect(screen.getByText('GET /customers/{id}')).toBeInTheDocument();
    expect(screen.getByText('Agents reach these tools through search_api and call_api.')).toBeInTheDocument();
    expect(screen.getByText('GET /internal/report [report]: a file response cannot be a tool.')).toBeInTheDocument();
  });

  it('filters by argument name and shows a tool\'s arguments when opened', async () => {
    mswServer.use(http.get('*/beacon/api/mcp/host-tools', () => HttpResponse.json({ enabled: true, inventory })));

    renderWithProviders(<HostToolsSection />);
    await screen.findByText('api_customer_overview');

    fireEvent.change(screen.getByLabelText('Search host tools'), { target: { value: 'request' } });
    expect(screen.queryByText('api_customer_overview')).not.toBeInTheDocument();

    fireEvent.click(screen.getByLabelText('Show details of api_login_attempts'));
    expect(screen.getByText('Properties: UserId, Page, PageSize')).toBeInTheDocument();
  });

  it('says so when the host exposes no endpoint tools', async () => {
    mswServer.use(http.get('*/beacon/api/mcp/host-tools', () => HttpResponse.json({ enabled: false, inventory: null })));

    renderWithProviders(<HostToolsSection />);

    expect(await screen.findByText('This host exposes no endpoint tools')).toBeInTheDocument();
  });
});
