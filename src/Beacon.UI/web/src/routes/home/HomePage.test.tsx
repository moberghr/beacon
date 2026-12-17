import { screen, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { http, HttpResponse } from 'msw';
import { renderWithProviders } from '@/test/render';
import { mswServer } from '../../../vitest.setup';
import HomePage from './HomePage';
import type { ExecutionUptimeTick, GetHomeTrendsResult } from './queries';

const TRENDS: GetHomeTrendsResult = {
  totalSubscriptions: 17,
  subscriptionDelta: 2,
  queryExecutions30d: 1480,
  queryExecutionsDelta: 12.5,
  notificationsSent30d: 312,
  notificationsDelta: -4,
  anomaliesOpen: 5,
  anomaliesAcknowledged: 3,
  anomaliesDelta: 1,
  avgExecutionMs: 412,
  avgExecutionDeltaPct: -3.2,
  fastestQueryName: 'Daily signups',
  fastestQueryMs: 38,
  fastestQueryDeltaMs: 0,
  slowestQueryName: 'Ledger reconciliation',
  slowestQueryMs: 2840,
  slowestQueryDeltaMs: 0,
  dataSourcesOnline: 4,
  recipientsCount: 11,
  integrationsCount: 2,
  subscriptionsSpark: [1, 2, 3],
  queriesSpark: [3, 2, 4],
  notificationsSpark: [1, 1, 2],
  anomaliesSpark: [0, 1, 0],
  queryTrend30d: [4, 6, 5],
  notificationsTrend30d: [1, 2, 1],
  perfBuckets: [],
};

const hours = (fill: ExecutionUptimeTick, overrides: Record<number, ExecutionUptimeTick> = {}) =>
  Array.from({ length: 24 }, (_, i) => overrides[i] ?? fill);

function serveHome({
  trends = TRENDS,
  ticks = hours('ok'),
  pendingPlans = 0,
}: {
  trends?: GetHomeTrendsResult;
  ticks?: ExecutionUptimeTick[];
  pendingPlans?: number;
} = {}) {
  mswServer.use(
    http.get('*/beacon/api/home/trends', () => HttpResponse.json(trends)),
    http.get('*/beacon/api/home/activity', () => HttpResponse.json({ items: [] })),
    http.get('*/beacon/api/home/migration-summary', () =>
      HttpResponse.json({ total: 0, successful: 0, executions: 0, errored: 0 }),
    ),
    http.get('*/beacon/api/home/task-summary', () => HttpResponse.json({ total: 0, open: 0, resolved: 0 })),
    http.get('*/beacon/api/home/uptime', () => HttpResponse.json({ ticks })),
    http.get('*/beacon/api/ai-actors/pending-plans/count', () => HttpResponse.json({ count: pendingPlans })),
  );
}

describe('HomePage', () => {
  it('greets the user by first name', async () => {
    serveHome();

    renderWithProviders(<HomePage />);

    expect(await screen.findByText('Hello, Tester.')).toBeInTheDocument();
  });

  it('says every run succeeded when every hour is clean', async () => {
    serveHome({ ticks: hours('ok', { 0: 'muted', 1: 'muted' }) });

    renderWithProviders(<HomePage />);

    const band = await screen.findByRole('region', { name: 'Run status' });
    expect(
      await within(band).findByText('Every scheduled run succeeded in the last 24 hours'),
    ).toBeInTheDocument();
    expect(
      within(band).getByRole('img', { name: 'Every scheduled run succeeded in the last 24 hours' }),
    ).toBeInTheDocument();
  });

  it('counts the hours with failed runs and links them to the run history', async () => {
    serveHome({ ticks: hours('ok', { 3: 'crit', 10: 'crit', 22: 'crit', 15: 'warn' }) });

    renderWithProviders(<HomePage />);

    const band = await screen.findByRole('region', { name: 'Run status' });
    expect(await within(band).findByText('Runs failed in 3 of the last 24 hours')).toBeInTheDocument();
    expect(within(band).getByText('Runs were also skipped in 1 hour.')).toBeInTheDocument();
    expect(await screen.findByRole('link', { name: 'Open notifications' })).toHaveAttribute('href', '/notifications');
  });

  it('says so when nothing ran', async () => {
    serveHome({ ticks: hours('muted') });

    renderWithProviders(<HomePage />);

    expect(await screen.findByText('No runs in the last 24 hours')).toBeInTheDocument();
  });

  it('shows the trend figures in the key figures panel', async () => {
    serveHome();

    renderWithProviders(<HomePage />);

    const panel = await screen.findByRole('region', { name: 'Key figures' });
    expect(await within(panel).findByText('17')).toBeInTheDocument();
    expect(within(panel).getByText('1,480')).toBeInTheDocument();
    expect(within(panel).getByText('312')).toBeInTheDocument();
    expect(within(panel).getByText('5')).toBeInTheDocument();
    expect(within(panel).getByText('412 ms')).toBeInTheDocument();
    expect(within(panel).getByText('2.84 s')).toBeInTheDocument();
    expect(within(panel).getByText('Ledger reconciliation')).toBeInTheDocument();
    expect(within(panel).getByText('11 recipients, 2 channel types')).toBeInTheDocument();
    expect(within(panel).getByText('4 data sources online')).toBeInTheDocument();
  });

  it('lists the open anomalies under Needs you', async () => {
    serveHome();

    renderWithProviders(<HomePage />);

    expect(await screen.findByText('5 open anomalies')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Open control tower' })).toHaveAttribute('href', '/control-tower');
  });

  it('lists the AI actor plans waiting for a decision', async () => {
    serveHome({ trends: { ...TRENDS, anomaliesOpen: 0 }, pendingPlans: 2 });

    renderWithProviders(<HomePage />);

    expect(
      await screen.findByText('2 AI actor plans pending in the projects you may decide for'),
    ).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Open AI Actors' })).toHaveAttribute('href', '/ai-actors');
  });

  it('says nothing needs the user when nothing waits', async () => {
    serveHome({ trends: { ...TRENDS, anomaliesOpen: 0 } });

    renderWithProviders(<HomePage />);

    expect(await screen.findByText('Nothing needs you right now.')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Open control tower' })).not.toBeInTheDocument();
  });

  it('never shows a bare loading text', async () => {
    serveHome();

    renderWithProviders(<HomePage />);

    expect(screen.queryByText(/Loading…/)).not.toBeInTheDocument();
    await screen.findByText('5 open anomalies');
    expect(screen.queryByText(/Loading…/)).not.toBeInTheDocument();
  });
});
