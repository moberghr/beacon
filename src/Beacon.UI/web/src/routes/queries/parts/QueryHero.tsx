import { Bell, Lock, Search, Zap } from 'lucide-react';
import { PageHeader, Button, Pill } from '@/components/beacon';
import { formatDateTime } from '@/lib/format';
import type { QueryDetail } from '../queries';

interface QueryHeroProps {
  query: QueryDetail;
  onExecute?: () => void;
  onAddSubscription?: () => void;
}

/**
 * Query page header: name, parent link, step kind and source as status, one description line.
 */
export function QueryHero({ query, onExecute, onAddSubscription }: QueryHeroProps) {
  const sourceLabel = query.aiActorName ?? 'User-defined';
  const stepLabel = query.isMultiStep ? 'multi-step' : 'single-step';
  const dataSourceText = query.dataSourceNames.length > 0
    ? query.dataSourceNames.join(', ')
    : '—';

  return (
    <PageHeader
      icon={Search}
      title={query.name}
      parent={[{ label: 'Queries', to: '/queries' }, { label: `#${query.id}` }]}
      status={
        <>
          <Pill>{stepLabel}</Pill>
          <Pill dot>{sourceLabel}</Pill>
          {query.isLocked && <Pill tone="warn"><Lock size={10} /> Locked</Pill>}
        </>
      }
      description={
        <>
          {stepLabel} query against <span className="mono">{dataSourceText}</span>, created {formatDateTime(query.createdTime)},{' '}
          {query.totalExecutions.toLocaleString()} run{query.totalExecutions === 1 ? '' : 's'} to date
        </>
      }
      actions={
        <>
          {onAddSubscription && (
            <Button icon={<Bell />} onClick={onAddSubscription}>Add subscription</Button>
          )}
          {onExecute && (
            <Button variant="primary" icon={<Zap />} onClick={onExecute}>Execute query</Button>
          )}
        </>
      }
    />
  );
}
