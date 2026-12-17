import { Inbox, RefreshCw, RotateCcw, UserCog, Zap } from 'lucide-react';
import { Button, PageHeader, Pill } from '@/components/beacon';
import { formatDateTime } from '@/lib/format';
import { SubscriptionStatus, type SubscriptionDetail } from '../queries';

interface SubscriptionHeroProps {
  subscription: SubscriptionDetail;
  canTest: boolean;
  canArchive: boolean;
  isTesting: boolean;
  isArchiving: boolean;
  isReactivating: boolean;
  onTest: () => void;
  onArchive: () => void;
  onReactivate: () => void;
  /** Admin only: opens the owner picker. Omitted, the action is not shown. */
  onChangeOwner?: () => void;
}

export function SubscriptionHero({
  subscription,
  canTest,
  canArchive,
  isTesting,
  isArchiving,
  isReactivating,
  onTest,
  onArchive,
  onReactivate,
  onChangeOwner,
}: SubscriptionHeroProps) {
  const isActive = subscription.status === SubscriptionStatus.Active;

  return (
    <PageHeader
      icon={Inbox}
      title={subscription.queryName}
      parent={{ label: 'Subscriptions', to: '/subscriptions' }}
      status={
        <>
          {isActive ? (
            <Pill tone="ok" dot>Active</Pill>
          ) : (
            <Pill dot>Archived</Pill>
          )}
          {subscription.aiActorId != null && <Pill tone="info">AI</Pill>}
        </>
      }
      description={
        <>
          <span className="mono">#{subscription.id}</span>
          {', '}
          {subscription.cronDescription || 'no schedule'}
          {subscription.cronNextAt && <>, next {formatDateTime(subscription.cronNextAt)}</>}
          {', '}
          {subscription.recipients.length} recipient{subscription.recipients.length === 1 ? '' : 's'}
        </>
      }
      actions={
        <>
          {onChangeOwner && (
            <Button icon={<UserCog />} onClick={onChangeOwner}>
              Change owner
            </Button>
          )}
          {isActive ? (
            <Button
              icon={<RefreshCw />}
              onClick={onArchive}
              disabled={!canArchive || isArchiving}
            >
              Archive
            </Button>
          ) : (
            <Button
              icon={<RotateCcw />}
              onClick={onReactivate}
              disabled={!canArchive || isReactivating}
            >
              {isReactivating ? 'Reactivating…' : 'Reactivate'}
            </Button>
          )}
          <Button
            variant="primary"
            icon={<Zap />}
            onClick={onTest}
            disabled={!canTest || isTesting}
          >
            {isTesting ? 'Testing…' : 'Test now'}
          </Button>
        </>
      }
    />
  );
}
