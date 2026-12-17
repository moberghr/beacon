/**
 * Class names for tables that cannot use `DataTable` (they need col-span, nested rows or a native `<table>`), so
 * they still look like it: the same head, row rhythm, numeric cells and hover. `DataTable` uses the same strings.
 */
export const tableStyles = {
  /** The bordered, rounded panel around a table. `overflow-clip` keeps a sticky head working. */
  frame: 'table-frame bg-surface border border-border rounded-lg overflow-clip',
  /** A native `<table>` inside the frame. */
  table: 'w-full border-collapse text-sm',
  /** Head row background and rule. */
  headRow: 'bg-surface border-b border-border',
  /** A head cell: sentence case, muted, medium weight. */
  headCell: 'px-4 py-2 text-left text-xs font-medium text-text-muted whitespace-nowrap',
  /** A body row. */
  row: 'border-b border-border last:border-b-0',
  /** Add to a row that can be opened. */
  rowInteractive: 'cursor-pointer hover:bg-surface-2',
  /** Add to the row a side panel currently shows. */
  rowSelected: 'bg-brand-50 hover:bg-brand-50',
  /** A body cell; vertical padding follows the density token. */
  cell: 'px-4 py-[var(--row-pad)] align-middle',
  /** Add to head and body cells that hold numbers. */
  numeric: 'text-right tabular-nums',
} as const;
