import { fireEvent, screen, within } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import { DatabaseEngineType } from '@/lib/enums';
import { renderWithProviders } from '@/test/render';
import { Dialog } from '@/components/ui/Dialog';
import type { QueryListItem } from '../queries';
import { QueryPeek, listedDataSources } from './QueryPeek';

const query: QueryListItem = {
  queryId: 5,
  name: 'Late settlements',
  description: 'Batches settled after the cutoff',
  createdTime: '2026-11-02T08:00:00Z',
  subscriptionsCount: 1,
  folderId: null,
  folderPath: null,
  aiActorId: null,
  aiActorName: null,
  steps: [
    {
      stepId: 2,
      stepOrder: 2,
      name: 'Accounts',
      sqlValue: 'SELECT id FROM accounts',
      dataSourceName: 'CRM',
      databaseEngineType: DatabaseEngineType.MSSQL,
    },
    {
      stepId: 1,
      stepOrder: 1,
      name: 'Batches',
      sqlValue: 'SELECT * FROM batches',
      dataSourceName: 'Ledger',
      databaseEngineType: null,
    },
  ],
  recentRuns: ['ok', 'warn'],
  averageExecutionMs: 410,
  lastRunTime: null,
};

describe('QueryPeek', () => {
  it('lists data sources once each in step order, with the engine of a database', () => {
    expect(listedDataSources({ steps: [...query.steps, { ...query.steps[0], stepId: 3, stepOrder: 3 }] })).toEqual([
      { name: 'Ledger', engine: null },
      { name: 'CRM', engine: 'SQL Server' },
    ]);
  });

  it('is a modal drawer below the wide breakpoint that keeps focus inside and closes on Escape', () => {
    const onClose = vi.fn();
    renderWithProviders(
      <QueryPeek queryId={5} query={query} loading={false} mode="drawer" focusRequest={0} onClose={onClose} />,
    );

    const drawer = screen.getByRole('dialog', { name: 'Query preview' });
    expect(drawer).toHaveAttribute('aria-modal', 'true');
    expect(drawer).toHaveFocus();
    expect(within(drawer).getByText('Last 2 runs: 1 succeeded, 1 skipped. Newest run was skipped.')).toBeInTheDocument();
    expect(within(drawer).getByText('410 ms')).toBeInTheDocument();
    const steps = within(drawer).getAllByRole('listitem').filter(x => x.querySelector('pre'));
    expect(steps.map(x => x.querySelector('pre')?.textContent)).toEqual(['SELECT * FROM batches', 'SELECT id FROM accounts']);

    const focusable = drawer.querySelectorAll<HTMLElement>('a[href], button, [tabindex="0"]');
    const last = focusable[focusable.length - 1];
    last.focus();
    fireEvent.keyDown(last, { key: 'Tab' });
    expect(within(drawer).getByRole('link', { name: 'Open query' })).toHaveFocus();

    fireEvent.keyDown(document.activeElement as HTMLElement, { key: 'Escape' });
    expect(onClose).toHaveBeenCalledTimes(1);
  });

  it('leaves Escape to a text field outside it', () => {
    const onClose = vi.fn();
    renderWithProviders(
      <>
        <input aria-label="Search" />
        <QueryPeek queryId={5} query={query} loading={false} mode="side" focusRequest={0} onClose={onClose} />
      </>,
    );

    fireEvent.keyDown(screen.getByRole('textbox', { name: 'Search' }), { key: 'Escape' });
    expect(onClose).not.toHaveBeenCalled();

    fireEvent.keyDown(document.body, { key: 'Escape' });
    expect(onClose).toHaveBeenCalledTimes(1);
  });

  it('leaves Escape to a modal dialog open above it', () => {
    const onClose = vi.fn();
    function Harness({ dialogOpen }: { dialogOpen: boolean }) {
      return (
        <>
          <QueryPeek queryId={5} query={query} loading={false} mode="side" focusRequest={0} onClose={onClose} />
          <Dialog open={dialogOpen} onClose={() => {}} title="Move to folder" closeOnEscape={false}>
            <p>content</p>
          </Dialog>
        </>
      );
    }
    const { rerender } = renderWithProviders(<Harness dialogOpen />);

    // An Escape nothing took, while the dialog is open: the peek behind it stays.
    fireEvent.keyDown(document.body, { key: 'Escape' });
    expect(onClose).not.toHaveBeenCalled();

    rerender(<Harness dialogOpen={false} />);
    fireEvent.keyDown(document.body, { key: 'Escape' });
    expect(onClose).toHaveBeenCalledTimes(1);
  });

  it('says when the query is not on the page shown, and still links to it', () => {
    renderWithProviders(
      <QueryPeek queryId={9} query={undefined} loading={false} mode="side" focusRequest={0} onClose={() => {}} />,
    );

    const peek = screen.getByRole('complementary', { name: 'Query preview' });
    expect(within(peek).getByText(/not on the page of the list shown/)).toBeInTheDocument();
    expect(within(peek).getByRole('link', { name: 'Open query' })).toHaveAttribute('href', '/queries/9');
  });

  it('shows a skeleton while the list loads', () => {
    renderWithProviders(
      <QueryPeek queryId={9} query={undefined} loading mode="side" focusRequest={0} onClose={() => {}} />,
    );

    expect(screen.getByRole('status')).toHaveTextContent('Loading the query preview');
  });
});
