import { useEffect, useRef, useState } from 'react';
import { refusalMeansExpired, renderEmbed, type EmbedRender } from './embedClient';

type ViewState = { kind: 'loading' } | { kind: 'ok'; data: EmbedRender } | { kind: 'expired' } | { kind: 'unavailable' };

interface EmbedViewProps {
  /** The embed token, from the fragment; null when the page was opened without one. */
  token: string | null;
  /** The frame marker of the served page; null when the page was not served by Beacon's embed route. */
  frameMarker: string | null;
  /** Tells the framing page the token has expired; at most once per page load (see `expiryNotifier`). */
  onExpired?: () => void;
}

/**
 * A read-only view of one embedded query: its title, columns and rows. With a token and a frame marker it always asks
 * Beacon, which alone decides whether the token is still valid; the viewer's clock only words a refusal.
 */
export function EmbedView({ token, frameMarker, onExpired }: EmbedViewProps) {
  const [state, setState] = useState<ViewState>(() =>
    token == null || frameMarker == null ? { kind: 'unavailable' } : { kind: 'loading' },
  );
  const renderedBefore = useRef(false);

  useEffect(() => {
    if (token == null || frameMarker == null) {
      return;
    }

    const controller = new AbortController();
    renderEmbed(token, frameMarker, controller.signal).then(
      outcome => {
        if (outcome.kind === 'ok') {
          renderedBefore.current = true;
          setState(outcome);
          return;
        }

        setState(
          outcome.kind === 'refused' && refusalMeansExpired(token, renderedBefore.current)
            ? { kind: 'expired' }
            : { kind: 'unavailable' },
        );
      },
      () => {
        // Aborted: the view is gone.
      },
    );

    return () => controller.abort();
    // One render per page load: a new token comes with a new page.
  }, [token, frameMarker]);

  useEffect(() => {
    if (state.kind === 'expired') {
      onExpired?.();
    }
  }, [state.kind, onExpired]);

  if (state.kind === 'loading') {
    return <Loading />;
  }

  if (state.kind === 'expired') {
    // The token has left the address, so reloading this frame cannot bring it back: only the page showing it can.
    return <Notice title="This view has expired" sub="The page showing it needs to refresh it." />;
  }

  if (state.kind === 'unavailable') {
    return <Notice title="This view is unavailable" />;
  }

  return <ResultTable data={state.data} />;
}

// The embed entry imports none of the app (embedBundle.test.ts), so the loading bars and the table classes are
// written out here. They follow src/components/data/tableStyles.ts: keep the two alike.
function Loading() {
  return (
    <div role="status" aria-live="polite" className="flex flex-col gap-2.5 p-4">
      <span className="sr-only">Loading the view</span>
      {['w-1/3', 'w-full', 'w-5/6', 'w-2/3'].map(width => (
        <span key={width} aria-hidden className={`block h-3 rounded-sm bg-border animate-skeleton ${width}`} />
      ))}
    </div>
  );
}

const HEAD_CELL = 'px-4 py-2 text-left text-xs font-medium text-text-muted whitespace-nowrap';
const BODY_CELL = 'px-4 py-[var(--row-pad)] align-middle whitespace-nowrap text-text';
const NUMERIC = ' text-right tabular-nums';

function Notice({ title, sub }: { title: string; sub?: string }) {
  return (
    <div role="status" className="flex min-h-[8rem] flex-col items-center justify-center gap-1 p-6 text-center">
      <p className="m-0 text-sm font-medium text-text">{title}</p>
      {sub && <p className="m-0 text-sm text-text-muted">{sub}</p>}
    </div>
  );
}

/** A row's own value of the column; never a property it inherits (`constructor`, `toString`, …). */
function valueOf(row: Record<string, unknown>, column: string): unknown {
  return Object.hasOwn(row, column) ? row[column] : null;
}

function ResultTable({ data }: { data: EmbedRender }) {
  // A column whose every value is a number is set like one: right-aligned, in tabular figures.
  const numeric = data.columns.map(
    column =>
      data.rows.some(row => typeof valueOf(row, column) === 'number') &&
      data.rows.every(row => {
        const value = valueOf(row, column);
        return value == null || typeof value === 'number';
      }),
  );
  return (
    <div className="flex flex-col gap-2.5 p-4">
      {data.title && <h1 className="m-0 text-lg font-semibold tracking-tightish text-text">{data.title}</h1>}
      <div className="max-h-[calc(100dvh-5.5rem)] overflow-auto rounded-lg border border-border bg-surface">
        <table className="w-full border-collapse text-sm">
          <thead className="sticky top-0 z-10 bg-surface shadow-[inset_0_-1px_0_var(--border)]">
            <tr>
              {/* Keyed by position: a result may name two columns alike (SELECT a.id, b.id). */}
              {data.columns.map((column, index) => (
                <th
                  key={index}
                  scope="col"
                  className={HEAD_CELL + (numeric[index] ? NUMERIC : '')}
                >
                  {column}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {data.rows.length === 0 ? (
              <tr>
                <td colSpan={Math.max(data.columns.length, 1)} className="px-4 py-8 text-center text-sm text-text-muted">
                  No rows
                </td>
              </tr>
            ) : (
              data.rows.map((row, rowIndex) => (
                <tr key={rowIndex} className="border-b border-border last:border-b-0 hover:bg-surface-2">
                  {data.columns.map((column, index) => (
                    <td key={index} className={BODY_CELL + (numeric[index] ? NUMERIC : '')}>
                      <Cell value={valueOf(row, column)} />
                    </td>
                  ))}
                </tr>
              ))
            )}
          </tbody>
        </table>
      </div>
      {data.truncated && (
        <p className="m-0 text-xs text-text-muted">
          Truncated at {data.maxRows.toLocaleString()} {data.maxRows === 1 ? 'row' : 'rows'}.
        </p>
      )}
    </div>
  );
}

function Cell({ value }: { value: unknown }) {
  if (value === null || value === undefined) {
    return <span className="text-text-subtle">—</span>;
  }

  return <>{typeof value === 'object' ? JSON.stringify(value) : String(value)}</>;
}
