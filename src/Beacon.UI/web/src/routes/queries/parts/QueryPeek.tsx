import { useEffect, useRef, type ReactNode } from 'react';
import { createPortal } from 'react-dom';
import { hasOpenModal } from '@/components/ui/modal';
import { Link } from 'react-router-dom';
import { X } from 'lucide-react';
import { Pill, SkeletonLines } from '@/components/beacon';
import { formatDate, formatDateTime, formatDuration, formatNumber, formatRelativeTime } from '@/lib/format';
import { DATABASE_ENGINE_LABEL } from '@/routes/data-sources/queries';
import type { QueryListItem } from '../queries';
import { RunStrip, describeRuns } from './RunStrip';

/** `side`: a panel beside the table on wide screens. `drawer`: a modal panel over the page on narrower ones. */
export type QueryPeekMode = 'side' | 'drawer';

interface QueryPeekProps {
  queryId: number;
  /** The listed query; undefined while the list loads or when it is not on the page shown. */
  query: QueryListItem | undefined;
  /** The list has not answered yet. */
  loading: boolean;
  mode: QueryPeekMode;
  /** Changes each time the user opens a preview: focus then moves into the panel. */
  focusRequest: number;
  onClose: () => void;
}

const FOCUSABLE =
  'a[href], button:not([disabled]), textarea:not([disabled]), input:not([disabled]), select:not([disabled]), [tabindex]:not([tabindex="-1"])';

/** The data sources a query's steps read, once each in step order, with their engine when they are a database. */
export function listedDataSources(query: Pick<QueryListItem, 'steps'>): { name: string; engine: string | null }[] {
  const sources = new Map<string, string | null>();
  const steps = (query.steps ?? []).toSorted((a, b) => a.stepOrder - b.stepOrder);
  for (const step of steps) {
    if (!sources.has(step.dataSourceName)) {
      const engine = step.databaseEngineType != null ? DATABASE_ENGINE_LABEL[step.databaseEngineType] : null;
      sources.set(step.dataSourceName, engine ?? null);
    }
  }
  return [...sources].map(([name, engine]) => ({ name, engine }));
}

/**
 * A query at a glance, from what the list already holds: how its runs went, where it lives, what it reads and its
 * steps' SQL. Beside the table it is a non-modal region; on narrower screens a modal drawer that keeps focus inside.
 * Escape closes it, unless another dialog or a text field outside it owns the key.
 */
export function QueryPeek({ queryId, query, loading, mode, focusRequest, onClose }: QueryPeekProps) {
  const panelRef = useRef<HTMLElement | null>(null);
  const onCloseRef = useRef(onClose);
  useEffect(() => {
    onCloseRef.current = onClose;
  });

  // The user opened it: take focus there, without scrolling the page. The drawer is modal, so it always takes focus.
  useEffect(() => {
    if (focusRequest > 0 || mode === 'drawer') {
      panelRef.current?.focus({ preventScroll: true });
    }
  }, [focusRequest, mode]);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      const panel = panelRef.current;
      if (!panel || e.defaultPrevented) {
        return;
      }
      const target = e.target instanceof Element ? e.target : null;
      const inside = target != null && panel.contains(target);
      if (e.key === 'Escape') {
        if (!inside) {
          // A dialog above the peek owns the key: a native modal one, or the drawer of another part of the page.
          if (hasOpenModal()) {
            return;
          }
          const modal = document.querySelector('[aria-modal="true"]');
          if (modal && modal !== panel) {
            return;
          }
          if (target?.closest('input, textarea, select, [contenteditable="true"]')) {
            return;
          }
        }
        e.preventDefault();
        onCloseRef.current();
        return;
      }
      if (e.key === 'Tab' && mode === 'drawer') {
        keepTabInside(e, panel);
      }
    };
    document.addEventListener('keydown', onKey);
    return () => document.removeEventListener('keydown', onKey);
  }, [mode]);

  useEffect(() => {
    if (mode !== 'drawer') {
      return undefined;
    }
    const previous = document.body.style.overflow;
    document.body.style.overflow = 'hidden';
    return () => {
      document.body.style.overflow = previous;
    };
  }, [mode]);

  const body = <PeekBody queryId={queryId} query={query} loading={loading} onClose={onClose} />;

  if (mode === 'drawer') {
    return createPortal(
      <div className="fixed inset-0 z-50">
        <div aria-hidden className="absolute inset-0 bg-black/35" onMouseDown={onClose} />
        <div
          ref={element => {
            panelRef.current = element;
          }}
          role="dialog"
          aria-modal="true"
          aria-label="Query preview"
          tabIndex={-1}
          className="absolute inset-y-0 right-0 w-[min(360px,100vw)] overflow-y-auto border-l border-border bg-surface shadow-pop"
        >
          {body}
        </div>
      </div>,
      document.body,
    );
  }

  return (
    <aside
      ref={element => {
        panelRef.current = element;
      }}
      aria-label="Query preview"
      tabIndex={-1}
      className="sticky top-[var(--page-head,0px)] max-h-[calc(100vh_-_var(--page-head,0px)_-_1.5rem)] overflow-y-auto rounded-lg border border-border bg-surface"
    >
      {body}
    </aside>
  );
}

function PeekBody({
  queryId,
  query,
  loading,
  onClose,
}: {
  queryId: number;
  query: QueryListItem | undefined;
  loading: boolean;
  onClose: () => void;
}) {
  return (
    <>
      <div className="sticky top-0 z-[1] flex items-center gap-2 border-b border-border bg-surface px-4 py-2.5">
        <Link
          to={`/queries/${queryId}`}
          className="inline-flex items-center rounded-sm border border-brand-700 bg-brand-600 px-2.5 py-1 text-sm font-medium text-white shadow-sm transition hover:bg-brand-700"
        >
          Open query
        </Link>
        <button
          type="button"
          aria-label="Close preview"
          onClick={onClose}
          className="ml-auto grid size-8 place-items-center rounded-sm text-text-muted transition hover:bg-surface-2 hover:text-text"
        >
          <X className="size-4" aria-hidden />
        </button>
      </div>
      {query ? (
        <PeekDetails query={query} />
      ) : loading ? (
        <SkeletonLines lines={6} label="Loading the query preview" />
      ) : (
        <p className="m-0 p-4 text-sm text-text-muted">
          This query is not on the page of the list shown. Open it to see its details.
        </p>
      )}
    </>
  );
}

function PeekDetails({ query }: { query: QueryListItem }) {
  const sources = listedDataSources(query);
  const steps = (query.steps ?? []).toSorted((a, b) => a.stepOrder - b.stepOrder);
  const runs = describeRuns(query.recentRuns);
  return (
    <>
      <section className="border-b border-border px-4 py-3">
        <h2 className="m-0 text-lg font-semibold leading-snug tracking-tightish text-text [overflow-wrap:anywhere]">
          {query.name}
        </h2>
        {query.description && <p className="m-0 mt-1 text-sm text-text-muted">{query.description}</p>}
        {query.aiActorName && (
          <Pill tone="info" className="mt-2" title="Managed by an AI actor">
            {query.aiActorName}
          </Pill>
        )}
      </section>

      <section className="border-b border-border px-4 py-3">
        <dl className="m-0 grid grid-cols-3 gap-2">
          <Stat label="Average time">{formatDuration(query.averageExecutionMs)}</Stat>
          <Stat label="Last run">
            {query.lastRunTime ? (
              <time dateTime={query.lastRunTime} title={formatDateTime(query.lastRunTime)}>
                {formatRelativeTime(query.lastRunTime)}
              </time>
            ) : (
              'Never'
            )}
          </Stat>
          <Stat label="Subscriptions">{formatNumber(query.subscriptionsCount)}</Stat>
        </dl>
      </section>

      <PeekSection title="Recent runs">
        {runs ? (
          <>
            <RunStrip runs={query.recentRuns} size="lg" decorative />
            <p className="m-0 mt-2 text-sm text-text">{runs}</p>
            <p className="m-0 mt-0.5 text-xs text-text-subtle">Oldest on the left, newest on the right.</p>
          </>
        ) : (
          <p className="m-0 text-sm text-text-subtle">No runs yet</p>
        )}
      </PeekSection>

      <PeekSection title="Details">
        <dl className="m-0 grid grid-cols-[96px_minmax(0,1fr)] gap-x-3 gap-y-1.5 text-sm">
          <dt className="text-text-muted">Folder</dt>
          <dd className="m-0 [overflow-wrap:anywhere]">
            {query.folderPath ?? <span className="text-text-muted">None</span>}
          </dd>
          <dt className="text-text-muted">Created</dt>
          <dd className="m-0">
            <time dateTime={query.createdTime} title={formatDateTime(query.createdTime)}>
              {formatDate(query.createdTime)}
            </time>
          </dd>
          <dt className="text-text-muted">{sources.length === 1 ? 'Data source' : 'Data sources'}</dt>
          <dd className="m-0">
            {sources.length === 0 ? (
              <span className="text-text-muted">None</span>
            ) : (
              <ul className="m-0 flex list-none flex-col gap-0.5 p-0">
                {sources.map(source => (
                  <li key={source.name} className="[overflow-wrap:anywhere]">
                    {source.name}
                    {source.engine && <span className="text-text-muted">, {source.engine}</span>}
                  </li>
                ))}
              </ul>
            )}
          </dd>
        </dl>
      </PeekSection>

      <PeekSection title={steps.length === 1 ? 'Step' : 'Steps'}>
        {steps.length === 0 ? (
          <p className="m-0 text-sm text-text-muted">This query has no steps yet.</p>
        ) : (
          <ol className="m-0 flex list-none flex-col gap-3 p-0">
            {steps.map(step => (
              <li key={step.stepId}>
                <div className="flex min-w-0 items-baseline justify-between gap-2">
                  <span className="min-w-0 truncate text-sm font-medium text-text">{step.name}</span>
                  <span className="min-w-0 shrink truncate text-xs text-text-muted">{step.dataSourceName}</span>
                </div>
                <pre
                  // oxlint-disable-next-line jsx-a11y/no-noninteractive-tabindex -- a scrolling block must be reachable by keyboard
                  tabIndex={0}
                  className="mono m-0 mt-1.5 overflow-x-auto rounded-sm border border-border bg-surface-sunk px-2.5 py-2 text-xs leading-relaxed text-text"
                >
                  {step.sqlValue}
                </pre>
              </li>
            ))}
          </ol>
        )}
        {steps.length > 1 && (
          <p className="m-0 mt-3 text-xs text-text-muted">Open the query to see how its steps are combined.</p>
        )}
      </PeekSection>
    </>
  );
}

function PeekSection({ title, children }: { title: string; children: ReactNode }) {
  return (
    <section className="border-b border-border px-4 py-3 last:border-b-0">
      <h3 className="m-0 mb-2 text-xs font-medium text-text-muted">{title}</h3>
      {children}
    </section>
  );
}

function Stat({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="min-w-0">
      <dt className="text-xs text-text-subtle">{label}</dt>
      <dd className="m-0 text-base font-semibold text-text">{children}</dd>
    </div>
  );
}

/** Tab and Shift+Tab cycle through the drawer's controls instead of leaving it. */
function keepTabInside(e: KeyboardEvent, container: HTMLElement) {
  const focusable = [...container.querySelectorAll<HTMLElement>(FOCUSABLE)];
  if (focusable.length === 0) {
    e.preventDefault();
    container.focus();
    return;
  }
  const first = focusable[0];
  const last = focusable[focusable.length - 1];
  const active = document.activeElement;
  if (!container.contains(active)) {
    e.preventDefault();
    first.focus();
    return;
  }
  if (e.shiftKey && (active === first || active === container)) {
    e.preventDefault();
    last.focus();
  } else if (!e.shiftKey && active === last) {
    e.preventDefault();
    first.focus();
  }
}
