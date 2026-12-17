import type { Key, ReactNode } from 'react';
import { ArrowDown, ArrowUp, ArrowUpDown, Inbox } from 'lucide-react';
import { cn } from '@/lib/utils';
import type { SortState } from '@/lib/paging';
import { useDensity } from '@/lib/useDensity';
import { Skeleton } from '@/components/beacon/ui/Skeleton';
import { EmptyState } from './EmptyState';
import { tableStyles } from './tableStyles';
import { Pager, type PagerProps } from './Pager';

export interface Column<T> {
  key: string;
  header: ReactNode;
  render: (row: T) => ReactNode;
  /** The server-side sort column (a property name of the row); makes the header a sort button. */
  sortKey?: string;
  /** Right-align the header and cells, for numbers. */
  align?: 'left' | 'right';
}

interface DataTableProps<T> {
  columns: Column<T>[];
  rows: T[];
  rowKey: (row: T, index: number) => Key;
  /** CSS grid-template-columns string for both header and rows. */
  gridTemplate: string;
  onRowClick?: (row: T) => void;
  empty?: ReactNode;
  className?: string;
  /** Accessible name for the table, announced by screen readers. */
  ariaLabel?: string;
  /** Current server sort; with `onSortChange`, columns that have a `sortKey` become sortable. */
  sort?: SortState | null;
  onSortChange?: (column: string) => void;
  /** Server paging; renders the pager under the rows. */
  paging?: Omit<PagerProps, 'className'>;
  /** Dims the rows while the next page or sort loads (the previous rows stay visible meanwhile). */
  loading?: boolean;
  /** No rows have arrived yet: skeleton rows take the place of the empty state. */
  pending?: boolean;
  /** Controls shown at the end of a row on hover and on keyboard focus; they sit over the last cells. */
  rowActions?: (row: T) => ReactNode;
  /** Marks the row a side panel currently shows. */
  isSelected?: (row: T) => boolean;
}

const SKELETON_ROWS = 6;
const SKELETON_WIDTHS = ['w-3/5', 'w-2/5', 'w-1/2', 'w-1/3', 'w-2/3'];

/**
 * Grid-based table. Sorting and paging are server-side: pass `sort` / `onSortChange` / `paging`, usually
 * by spreading `usePagedList(...).tableProps`. The table itself never reorders or slices rows.
 */
export function DataTable<T>({
  columns,
  rows,
  rowKey,
  gridTemplate,
  onRowClick,
  empty,
  className,
  ariaLabel,
  sort,
  onSortChange,
  paging,
  loading,
  pending,
  rowActions,
  isSelected,
}: DataTableProps<T>) {
  const density = useDensity();
  const showSkeleton = pending === true && rows.length === 0;
  const hasRows = rows.length > 0;
  return (
    <div
      data-density={density}
      className={cn(
        tableStyles.frame,
        className,
      )}
    >
      {/* The table holds rows only: the loading and empty states and the pager are its siblings in the frame. */}
      <div
        role="table"
        aria-label={ariaLabel ?? 'Data table'}
        aria-rowcount={(paging?.totalCount ?? rows.length) + 1}
        aria-busy={loading || pending || undefined}
      >
        <div
          role="row"
          className="sticky top-(--page-head,0px) z-10 grid gap-2.5 px-4 py-2 bg-surface border-b border-border text-xs font-medium text-text-muted"
          style={{ gridTemplateColumns: gridTemplate }}
        >
          {columns.map(c => {
            const sortable = c.sortKey != null && onSortChange != null;
            const active = sortable && sort?.column.toLowerCase() === c.sortKey!.toLowerCase();
            return (
              <div
                role="columnheader"
                key={c.key}
                aria-sort={active ? (sort!.direction === 'asc' ? 'ascending' : 'descending') : undefined}
                className={cn(c.align === 'right' && 'text-right')}
              >
                {sortable ? (
                  <button
                    type="button"
                    onClick={() => onSortChange!(c.sortKey!)}
                    className={cn(
                      'inline-flex items-center gap-1 rounded-xs font-medium hover:text-text',
                      active && 'text-text',
                      c.align === 'right' && 'flex-row-reverse',
                    )}
                  >
                    {c.header}
                    {active ? (
                      sort!.direction === 'asc' ? <ArrowUp className="size-3" /> : <ArrowDown className="size-3" />
                    ) : (
                      <ArrowUpDown className="size-3 opacity-40" />
                    )}
                  </button>
                ) : (
                  c.header
                )}
              </div>
            );
          })}
        </div>

        {hasRows && (
          <div className={cn(loading && 'opacity-60 transition-opacity')}>
            {rows.map((row, index) => (
              <div
                key={rowKey(row, index)}
                role="row"
                className={cn(
                  'group/row relative grid gap-2.5 px-4 py-(--row-pad) border-b border-border last:border-b-0 items-center text-sm',
                  onRowClick && 'cursor-pointer hover:bg-surface-2 focus-visible:-outline-offset-2',
                  isSelected?.(row) && 'bg-brand-50 hover:bg-brand-50',
                )}
                style={{ gridTemplateColumns: gridTemplate }}
                onClick={
                  onRowClick
                    ? e => {
                        // Ignore clicks on interactive content inside cells —
                        // the cell control owns that click, not the row.
                        const interactive = (e.target as HTMLElement).closest(
                          'button, a, input, select, textarea, [role="button"]',
                        );
                        if (interactive && e.currentTarget.contains(interactive)) {
                          return;
                        }
                        onRowClick(row);
                      }
                    : undefined
                }
                tabIndex={onRowClick ? 0 : undefined}
                aria-selected={isSelected ? isSelected(row) : undefined}
                onKeyDown={
                  onRowClick
                    ? e => {
                        // Only the row's own keys: a link or button inside it keeps Enter and Space for itself.
                        if (e.target !== e.currentTarget) return;
                        if (e.key === 'Enter' || e.key === ' ') {
                          e.preventDefault();
                          onRowClick(row);
                        }
                      }
                    : undefined
                }
              >
                {columns.map(c => (
                  <div role="cell" key={c.key} className={cn('min-w-0', c.align === 'right' && 'text-right tabular-nums')}>
                    {c.render(row)}
                  </div>
                ))}
                {/* Drawn only on hover or focus, but always in the tab order: a keyboard reaches the actions, and a dialog
                    one of them opens can give focus back to it. */}
                {rowActions && (
                  <div role="cell" className="pointer-events-none absolute right-2 top-1/2 flex -translate-y-1/2 items-center gap-0.5 rounded-md border border-border bg-surface p-0.5 opacity-0 shadow-sm group-hover/row:pointer-events-auto group-hover/row:opacity-100 group-focus-within/row:pointer-events-auto group-focus-within/row:opacity-100">
                    {rowActions(row)}
                  </div>
                )}
              </div>
            ))}
          </div>
        )}
      </div>

      {!hasRows && (
        <div className={cn(loading && 'opacity-60 transition-opacity')}>
          {showSkeleton ? (
            <div role="status" aria-live="polite">
              <span className="sr-only">Loading {ariaLabel ?? 'rows'}</span>
              {Array.from({ length: SKELETON_ROWS }, (_, rowIndex) => (
                <div
                  key={rowIndex}
                  aria-hidden
                  className="grid gap-2.5 px-4 py-[calc(var(--row-pad)+4px)] border-b border-border last:border-b-0 items-center"
                  style={{ gridTemplateColumns: gridTemplate }}
                >
                  {columns.map((c, columnIndex) => (
                    <Skeleton
                      key={c.key}
                      className={cn(
                        SKELETON_WIDTHS[(rowIndex + columnIndex) % SKELETON_WIDTHS.length],
                        c.align === 'right' && 'ml-auto',
                      )}
                    />
                  ))}
                </div>
              ))}
            </div>
          ) : (
            (empty ?? (
              <EmptyState
                icon={<Inbox />}
                title="Nothing here yet"
                description="Items will appear once they're created."
              />
            ))
          )}
        </div>
      )}
      {paging && <Pager {...paging} className="border-t border-border" />}
    </div>
  );
}
