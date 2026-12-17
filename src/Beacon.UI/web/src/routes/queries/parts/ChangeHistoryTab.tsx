import { AlertTriangle, Clock } from 'lucide-react';
import { Pill, SkeletonLines } from '@/components/beacon';
import { tableStyles } from '@/components/data/tableStyles';
import { cn } from '@/lib/utils';
import { EmptyState } from '@/components/data/EmptyState';
import { Pager } from '@/components/data/Pager';
import { formatDateTime } from '@/lib/format';
import {
  CHANGE_SOURCE_LABEL,
  useQueryChangeHistoryList,
  type QueryChangeHistoryEntry,
} from '../queries';

interface ChangeHistoryTabProps {
  queryId: number;
}

export function ChangeHistoryTab({ queryId }: ChangeHistoryTabProps) {
  const list = useQueryChangeHistoryList(queryId);
  const { isLoading, isError, error } = list;

  if (isError) {
    return (
      <div className="p-4">
        <EmptyState
          icon={<AlertTriangle size={20} />}
          title="Failed to load change history"
          description={error instanceof Error ? error.message : 'Unknown error'}
        />
      </div>
    );
  }

  const changes = list.items;

  if (!isLoading && changes.length === 0) {
    return (
      <div className="p-4">
        <EmptyState
          icon={<Clock size={20} />}
          title="No SQL changes recorded"
          description="Edits to this query's SQL will appear here once tracked."
        />
      </div>
    );
  }

  return (
    <div className="overflow-x-auto">
      {isLoading && <div className="p-4"><SkeletonLines lines={3} label="Loading change history" /></div>}
      {!isLoading && (
        <div className={tableStyles.frame}>
        <table className={tableStyles.table}>
          <thead>
            <tr className={tableStyles.headRow}>
              {['Changed at', 'Step', 'Source', 'Author', 'Reason'].map(h => (
                <th key={h} scope="col" className={tableStyles.headCell}>
                  {h}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {changes.map(c => <ChangeRow key={c.id} entry={c} />)}
          </tbody>
        </table>
        </div>
      )}
      {changes.length > 0 && (
        <Pager {...list.tableProps.paging} />
      )}
    </div>
  );
}

function ChangeRow({ entry }: { entry: QueryChangeHistoryEntry }) {
  const sourceLabel = CHANGE_SOURCE_LABEL[entry.changeSource] ?? `source ${entry.changeSource}`;
  const author = entry.aiActorName ?? entry.userId ?? 'unknown';

  return (
    <tr className={tableStyles.row}>
      <td className={cn(tableStyles.cell, 'text-text-subtle')}>{formatDateTime(entry.changedAt)}</td>
      <td className={tableStyles.cell}>
        <span className="mono">#{entry.queryStepOrder}</span>
        <span className="text-text-subtle"> {entry.queryStepName ?? '—'}</span>
      </td>
      <td className={tableStyles.cell}>
        <Pill tone={entry.changeSource === 2 ? 'info' : 'neutral'}>{sourceLabel}</Pill>
      </td>
      <td className={tableStyles.cell}><span className="mono">{author}</span></td>
      <td className={cn(tableStyles.cell, 'text-text-muted max-w-[360px] truncate')}>
        {entry.changeReason ?? <span className="text-text-subtle">—</span>}
      </td>
    </tr>
  );
}
