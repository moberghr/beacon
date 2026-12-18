import { fireEvent, screen, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { Route, Routes } from 'react-router-dom';
import { describe, expect, it } from 'vitest';
import { renderWithProviders } from '@/test/render';
import { mswServer } from '../../../vitest.setup';
import QueryVersionComparePage from './QueryVersionComparePage';
import QueryVersionsPage from './QueryVersionsPage';

function version(id: number, number: number, overrides: Record<string, unknown> = {}) {
  return {
    id, versionNumber: number, label: null, status: 2, name: 'Orders', description: null, finalQuery: null,
    createdTime: '2026-12-01T08:00:00Z', createdByUserName: 'Ada', changeSource: 'Edit', changeReason: null, stepCount: 1, steps: [],
    ...overrides,
  };
}

function step(sql: string) {
  return { stepOrder: 1, sqlValue: sql, dataSourceId: 3, dataSourceName: 'Warehouse', name: 'Load', description: null };
}

function renderRoutes(at: string) {
  return renderWithProviders(
    <Routes>
      <Route path="/queries/:id/versions" element={<QueryVersionsPage />} />
      <Route path="/queries/:id/versions/compare" element={<QueryVersionComparePage />} />
    </Routes>,
    { initialEntries: [at] },
  );
}

describe('comparing two versions of a query', () => {
  it('opens the comparison of the two ticked versions, the older one first', async () => {
    const diffs: URL[] = [];
    mswServer.use(
      http.get('*/beacon/api/queries/5/versions', () => HttpResponse.json({ items: [version(13, 3), version(12, 2), version(11, 1)], totalCount: 3, pageCount: 1 })),
      http.get('*/beacon/api/query-versions/diff', ({ request }) => {
        diffs.push(new URL(request.url));
        return HttpResponse.json({
          versionA: version(11, 1, { steps: [step('SELECT 1')] }),
          versionB: version(13, 3, { steps: [step('SELECT 2')], finalQuery: 'SELECT * FROM step1' }),
          nameChanged: false, descriptionChanged: false, finalQueryChanged: true,
          stepDiffs: [{ stepOrder: 1, diffType: 1, stepA: step('SELECT 1'), stepB: step('SELECT 2') }],
        });
      }),
    );

    renderRoutes('/queries/5/versions');

    const compare = await screen.findByRole('button', { name: 'Compare' });
    expect(compare).toBeDisabled();
    fireEvent.click(await screen.findByRole('checkbox', { name: 'Compare version 3' }));
    fireEvent.click(screen.getByRole('checkbox', { name: 'Compare version 1' }));
    expect(screen.getByRole('checkbox', { name: 'Compare version 2' })).toBeDisabled();
    fireEvent.click(compare);

    expect(await screen.findByText('v1 compared with v3')).toBeInTheDocument();
    expect(diffs[0].searchParams.get('versionIdA')).toBe('11');
    expect(diffs[0].searchParams.get('versionIdB')).toBe('13');
    expect(screen.getByText('SELECT 1')).toBeInTheDocument();
    expect(screen.getByText('SELECT 2')).toBeInTheDocument();
    expect(screen.getByText('SELECT * FROM step1')).toBeInTheDocument();
    expect(screen.getAllByText('Changed')).toHaveLength(2);
  });

  it('says so when the two versions do not differ', async () => {
    mswServer.use(
      http.get('*/beacon/api/query-versions/diff', () =>
        HttpResponse.json({
          versionA: version(11, 1, { steps: [step('SELECT 1')] }),
          versionB: version(12, 2, { steps: [step('SELECT 1')] }),
          nameChanged: false, descriptionChanged: false, finalQueryChanged: false,
          stepDiffs: [{ stepOrder: 1, diffType: 0, stepA: step('SELECT 1'), stepB: step('SELECT 1') }],
        })),
    );

    renderRoutes('/queries/5/versions/compare?a=11&b=12');

    expect(await screen.findByText('No differences')).toBeInTheDocument();
    expect(within(screen.getByText('Load').closest('div') as HTMLElement).getByText('Unchanged')).toBeInTheDocument();
  });

  it('shows a step only one of the versions has as added or removed', async () => {
    mswServer.use(
      http.get('*/beacon/api/query-versions/diff', () =>
        HttpResponse.json({
          versionA: version(11, 1), versionB: version(12, 2),
          nameChanged: true, descriptionChanged: false, finalQueryChanged: false,
          stepDiffs: [
            { stepOrder: 1, diffType: 3, stepA: step('SELECT old'), stepB: null },
            { stepOrder: 2, diffType: 2, stepA: null, stepB: step('SELECT new') },
          ],
        })),
    );

    renderRoutes('/queries/5/versions/compare?a=11&b=12');

    expect(await screen.findByText('Removed')).toBeInTheDocument();
    expect(screen.getByText('Added')).toBeInTheDocument();
    expect(screen.getByText('SELECT old')).toBeInTheDocument();
    expect(screen.getByText('SELECT new')).toBeInTheDocument();
    expect(screen.getAllByText('Not in this version')).toHaveLength(2);
  });

  it('asks for two versions when the link names none, and shows the server refusal of versions of different queries', async () => {
    const { unmount } = renderRoutes('/queries/5/versions/compare?a=11');
    expect(await screen.findByText('Choose two versions')).toBeInTheDocument();
    unmount();

    mswServer.use(
      http.get('*/beacon/api/query-versions/diff', () =>
        HttpResponse.json({ title: 'Bad request', detail: 'The two versions belong to different queries.', status: 400 }, { status: 400 })),
    );
    renderRoutes('/queries/5/versions/compare?a=11&b=99');

    expect(await screen.findByText('The versions could not be compared')).toBeInTheDocument();
  });
});
