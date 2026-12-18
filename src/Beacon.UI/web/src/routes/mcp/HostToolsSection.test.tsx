import { describe, expect, it } from 'vitest';
import { http, HttpResponse } from 'msw';
import { fireEvent, screen, within } from '@testing-library/react';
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
  notExposed: ['POST /logins/search [login_attempts] is marked read-only on POST; it is exposed as a read.'],
};

describe('HostToolsSection', () => {
  it('lists the tools, their mode and the startup warnings', async () => {
    mswServer.use(http.get('*/beacon/api/mcp/host-tools', () => HttpResponse.json({ enabled: true, inventory })));

    renderWithProviders(<HostToolsSection />);

    expect(await screen.findByText('api_customer_overview')).toBeInTheDocument();
    expect(screen.getByText('GET /customers/{id}')).toBeInTheDocument();
    expect(screen.getByText('Agents reach these tools through search_api and call_api.')).toBeInTheDocument();
    expect(screen.getByText('Startup warnings about marked endpoints (1)')).toBeInTheDocument();
    expect(screen.getByText('POST /logins/search [login_attempts] is marked read-only on POST; it is exposed as a read.')).toBeInTheDocument();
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

  it('marks a tool that writes, and one that writes destructively', async () => {
    const write = { ...inventory.tools[0], name: 'book_leave', toolName: 'api_book_leave', httpMethod: 'POST', route: '/leave', readOnly: false, destructive: false };
    const destructive = { ...write, name: 'withdraw_leave', toolName: 'api_withdraw_leave', httpMethod: 'DELETE', route: '/leave/{id}', destructive: true };
    mswServer.use(
      http.get('*/beacon/api/mcp/host-tools', () =>
        HttpResponse.json({ enabled: true, inventory: { ...inventory, writeToolsAllowed: true, tools: [inventory.tools[0], write, destructive] } })),
    );

    renderWithProviders(<HostToolsSection />);

    const row = (name: string) => within(screen.getByText(name).closest('tr') as HTMLElement);
    await screen.findByText('api_book_leave');
    expect(row('api_book_leave').getByText('Writes')).toBeInTheDocument();
    expect(row('api_withdraw_leave').getByText('Writes, destructive')).toBeInTheDocument();
    expect(row('api_customer_overview').getByText('Read-only')).toBeInTheDocument();
    expect(screen.getByText(/Write tools are allowed\./)).toBeInTheDocument();
  });

  it('says so when the host exposes no endpoint tools', async () => {
    mswServer.use(http.get('*/beacon/api/mcp/host-tools', () => HttpResponse.json({ enabled: false, inventory: null })));

    renderWithProviders(<HostToolsSection />);

    expect(await screen.findByText('This host exposes no endpoint tools')).toBeInTheDocument();
  });
});
