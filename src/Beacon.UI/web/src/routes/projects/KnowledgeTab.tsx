import { useEffect, useRef, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { toast } from 'sonner';
import { AlertTriangle, Files, Library, Pencil, PlugZap, Plus, Power, PowerOff, RefreshCw, Trash2, Users } from 'lucide-react';
import { Button, CardBody, Pill } from '@/components/beacon';
import { DataTable, type Column } from '@/components/data/DataTable';
import { EmptyState } from '@/components/data/EmptyState';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import type { BackgroundTaskStatus, BackgroundTaskTicket } from '@/api/generated/beacon-api';
import { describeError, httpErrorInfo } from '@/lib/api';
import { BackgroundTaskState, DocumentAudience, KnowledgeSourceType, WebsiteReadMode } from '@/lib/enums';
import { formatDateTime, formatNumber, formatRelativeTime } from '@/lib/format';
import { isBackgroundTaskFinished } from '@/lib/useBackgroundTask';
import { audienceLabel, KnowledgeSourceAudienceDialog } from './KnowledgeSourceAudienceDialog';
import { describeTestStatus, KnowledgeSourceDialog } from './KnowledgeSourceDialog';
import { KnowledgeSuggestions } from './KnowledgeSuggestions';
import { PushSourceDialog } from './PushSourceDialog';
import { QuestionAnswers } from './QuestionAnswers';
import { AddUploadSourceDialog, UploadedFilesDialog } from './UploadSourceDialog';
import { describeWebsiteTestStatus, WebsiteSourceDialog } from './WebsiteSourceDialog';
import {
  useKnowledgeSources,
  useKnowledgeSourceSyncStatus,
  useRemoveKnowledgeSource,
  useSetKnowledgeSourceEnabled,
  useStartKnowledgeSourceSync,
  useTestKnowledgeSource,
  useTestWebsiteSource,
  type KnowledgeSourceEntry,
} from './queries';

/** Who may add and change knowledge sources, said to everyone else. */
export const KNOWLEDGE_SOURCE_MANAGERS_NOTE =
  'Only a DataSourceAdmin who is a project admin of this project (or an Admin) adds or changes knowledge sources.';

/** Said when a sync cannot start because one is queued or running (429). */
export const SYNC_ALREADY_RUNNING =
  'A sync of this knowledge source is already running. Wait for it to finish, then try again.';

/** Said when the sync's progress cannot be read after retries: the sync itself may still be running. */
export const SYNC_PROGRESS_UNKNOWN =
  'Could not read the sync progress. The sync may still be running; reload the list in a minute.';

function isPush(source: KnowledgeSourceEntry): boolean {
  return source.type === KnowledgeSourceType.Push;
}

/** The source that holds the project's question-and-answer pairs: nothing to edit, test or sync. */
function isQuestionAnswers(source: KnowledgeSourceEntry): boolean {
  return source.type === KnowledgeSourceType.QuestionAnswers;
}

/** A source files are uploaded to: its files dialog takes the place of an edit form, a test and a sync. */
function isUpload(source: KnowledgeSourceEntry): boolean {
  return source.type === KnowledgeSourceType.Upload;
}

/** A website whose public pages are read: tested and synced like a Confluence site, without spaces, labels or credentials. */
function isWebsite(source: KnowledgeSourceEntry): boolean {
  return source.type === KnowledgeSourceType.Website;
}

/** The host of a site URL, for the list; the URL as given when it does not parse. */
function siteHost(baseUrl: string): string {
  try {
    return new URL(baseUrl).host;
  } catch {
    return baseUrl;
  }
}

/** Said for a removal refused while a sync runs, if the server gives no title. */
const REMOVE_BLOCKED_BY_SYNC =
  'A sync of this knowledge source is queued or running: remove it once the sync has finished.';

/** Why a website's sync did not finish, for the codes that say something else about a Confluence site. */
function describeWebsiteFailure(code: string | null | undefined): string | null {
  switch (code) {
    case 'site_unauthorized':
    case 'site_forbidden':
      return 'The website refused the request or asks for a sign-in. Beacon reads public pages only.';
    case 'site_unreachable':
      return 'The website could not be reached. Try again later.';
    case 'site_rate_limited':
      return 'The website is limiting requests right now. Try again later.';
    case 'site_error':
      return 'The website answered its address with an error. Check the address, or try again later.';
    case 'site_malformed':
      return 'The address does not lead to a web page or a sitemap Beacon can read. Check the address and how the pages are found.';
    case 'site_moved':
      return 'The website redirects to an address this source does not cover. Edit the source and enter the address it leads to.';
    case 'site_robots_disallowed':
      return "The website's robots.txt does not allow Beacon to read this address.";
    case 'site_robots_unreadable':
      return "The website's robots.txt could not be read, so nothing else was. Try again later.";
    case 'site_no_text':
      return 'No page had any text to import. A website that shows its pages with JavaScript cannot be read.';
    case 'site_no_pages':
      return 'The sitemap lists no page on its own host. Edit the source and enter the sitemap of the host whose pages you want.';
    case 'knowledge_sources_off':
      return 'Reading websites is turned off on this server, so the sync did not run.';
    default:
      return null;
  }
}

/**
 * A sync that did not finish says why by its code; the server log has the rest. One map for the live toast and the
 * stored outcome of a row.
 */
export function describeSyncFailure(
  status: Pick<BackgroundTaskStatus, 'state' | 'failureCode'>,
  type: KnowledgeSourceType = KnowledgeSourceType.Confluence,
): string {
  const ofWebsite = type === KnowledgeSourceType.Website ? describeWebsiteFailure(status.failureCode) : null;
  if (ofWebsite != null) {
    return ofWebsite;
  }
  switch (status.failureCode) {
    case 'site_unauthorized':
      return 'Confluence rejected the e-mail or API token; the token may have expired. Edit the source, enter new credentials, and sync again.';
    case 'site_forbidden':
      return 'The Confluence account is not allowed to read this space. Give it access in Confluence, then sync again.';
    case 'site_unreachable':
      return 'The Confluence site could not be reached. Try again later.';
    case 'site_rate_limited':
      return 'Confluence is limiting requests right now. Try again later.';
    case 'site_error':
      return 'Confluence reported an error. Try again later.';
    case 'site_malformed':
      return 'The Confluence site gave an unexpected answer. Try again later; if it keeps happening, ask your administrator.';
    case 'host_not_allowed':
      return "This Beacon's configuration does not allow the site or its settings. Ask an administrator.";
    case 'listing_stalled':
      return 'Too many pages changed at once to finish within the page limit. Ask an administrator to raise Beacon:KnowledgeSources:MaxPagesPerSync.';
    case 'sync_timeout':
      return 'The sync ran out of time. Run it again.';
    case 'forbidden':
      if (status.state === BackgroundTaskState.Skipped) {
        return 'The sync was skipped: the person who started it, or created this source, no longer has access, or holds the DataSourceAdmin permission only through single sign-on. Start the sync by hand, or have an administrator assign the role in Beacon.';
      }
      return "You can no longer change this project's knowledge sources, so the sync did not run.";
    case 'not_found':
    case 'knowledge_source_archived':
      return 'The knowledge source no longer exists, so the sync did not run.';
    case 'knowledge_source_disabled':
      return 'The knowledge source is disabled. Enable it, then sync again.';
    case 'knowledge_sources_off':
      return 'Knowledge sources are turned off on this server, so the sync did not run.';
    case 'credentials_unreadable':
      return 'The stored credentials could not be read. Edit the source, enter the e-mail and API token again, save, and sync again.';
    case 'abandoned':
      return 'The sync stopped without finishing. Try again.';
    case 'cancelled':
      return 'The sync was cancelled.';
    case 'enqueue_failed':
      return 'The sync could not be handed to the background worker. Try again.';
    case 'no_executor':
      return 'This server cannot run this kind of sync. Ask an administrator.';
    case 'busy':
      return 'Another sync of this knowledge source was already running, so this one did not run.';
    default:
      return 'The sync failed. Try again later; if it keeps failing, ask your administrator to check the server log.';
  }
}

/** The newest sync of a row as a pill, with when it happened; a live follow-up of a sync (its state) wins. */
function LastSync({ source, liveState }: { source: KnowledgeSourceEntry; liveState: BackgroundTaskState | null }) {
  if (isPush(source)) {
    return <span className="text-text-muted">Pushed by an API key</span>;
  }
  if (isQuestionAnswers(source)) {
    return <span className="text-text-muted">Written in Beacon</span>;
  }
  if (isUpload(source)) {
    return <span className="text-text-muted">Uploaded files</span>;
  }
  const state = liveState ?? source.lastSyncState;
  if (state == null) {
    return <Pill title="This source has not been synced yet.">Never synced</Pill>;
  }
  const stored = liveState == null;
  const notices = stored && state === BackgroundTaskState.Succeeded ? (source.lastSyncWarningCount ?? 0) : 0;
  const time = stored
    ? (source.lastSyncFinishedTime ?? source.lastSyncStartedTime ?? source.lastSyncRequestedTime)
    : null;
  const failure =
    stored && (state === BackgroundTaskState.Failed || state === BackgroundTaskState.Skipped)
      ? describeSyncFailure({ state, failureCode: source.lastSyncFailureCode }, source.type)
      : null;

  let pill;
  switch (state) {
    case BackgroundTaskState.Queued:
      pill = <Pill tone="info">Queued</Pill>;
      break;
    case BackgroundTaskState.Running:
      pill = <Pill tone="info">Running</Pill>;
      break;
    case BackgroundTaskState.Succeeded:
      pill =
        notices > 0 ? (
          <Pill tone="warn" title="Some pages were left out or the run did not finish; sync again to continue.">
            Synced with {notices} {notices === 1 ? 'notice' : 'notices'}
          </Pill>
        ) : (
          <Pill tone="ok">Synced</Pill>
        );
      break;
    case BackgroundTaskState.Skipped:
      pill = <Pill tone="warn">Skipped</Pill>;
      break;
    default:
      pill = <Pill tone="crit">Failed</Pill>;
  }

  return (
    <div className="min-w-0 flex flex-col items-start gap-1">
      <div className="flex flex-wrap items-center gap-1.5">
        {pill}
        {time && (
          <span className="text-text-muted text-xs" title={formatDateTime(time)}>
            {formatRelativeTime(time)}
          </span>
        )}
      </div>
      {failure && <div className="text-text-muted text-xs">{failure}</div>}
    </div>
  );
}

/**
 * The project's knowledge sources (Confluence sites and websites whose pages it imports, push sources other systems write documents
 * to, upload sources, the one that holds its questions and answers), a page of 20 at a time, below the pairs themselves. Everyone who reads the project sees them; `canManage` (DataSourceAdmin and a project admin
 * of the project, or an Admin) manages the ones whose type the deployment has on, and `canCurate` (a project admin, or an
 * Admin) writes the pairs and reviews what others suggested. The stored credentials are never shown.
 */
export function KnowledgeTab({
  projectId,
  canManage,
  confluenceEnabled = true,
  pushEnabled = false,
  questionAnswersEnabled = false,
  suggestionsEnabled = false,
  uploadsEnabled = false,
  websitesEnabled = false,
  canCurate = false,
}: {
  projectId: number;
  canManage: boolean;
  confluenceEnabled?: boolean;
  pushEnabled?: boolean;
  questionAnswersEnabled?: boolean;
  suggestionsEnabled?: boolean;
  uploadsEnabled?: boolean;
  websitesEnabled?: boolean;
  canCurate?: boolean;
}) {
  const sources = useKnowledgeSources(projectId);
  const setEnabled = useSetKnowledgeSourceEnabled(projectId);
  const test = useTestKnowledgeSource();
  const testWebsite = useTestWebsiteSource();
  const [editing, setEditing] = useState<KnowledgeSourceEntry | null>(null);
  const [adding, setAdding] = useState(false);
  const [editingPush, setEditingPush] = useState<KnowledgeSourceEntry | null>(null);
  const [addingPush, setAddingPush] = useState(false);
  const [editingWebsite, setEditingWebsite] = useState<KnowledgeSourceEntry | null>(null);
  const [addingWebsite, setAddingWebsite] = useState(false);
  const [addingUpload, setAddingUpload] = useState(false);
  const [filesOf, setFilesOf] = useState<KnowledgeSourceEntry | null>(null);
  const [changingAudience, setChangingAudience] = useState<KnowledgeSourceEntry | null>(null);
  const [testingId, setTestingId] = useState<number | null>(null);
  const [removing, setRemoving] = useState<KnowledgeSourceEntry | null>(null);
  const remove = useRemoveKnowledgeSource(projectId);
  // The state of each row's live follow-up of a sync, while one is active.
  const [liveSyncs, setLiveSyncs] = useState<Record<number, BackgroundTaskState>>({});
  const setLiveSync = (id: number, state: BackgroundTaskState | null) =>
    setLiveSyncs((prev) => {
      if ((prev[id] ?? null) === state) {
        return prev;
      }
      const next = { ...prev };
      if (state == null) {
        delete next[id];
      } else {
        next[id] = state;
      }
      return next;
    });

  const onConfirmRemove = async () => {
    if (removing == null) {
      return;
    }
    try {
      await remove.mutateAsync(removing.id);
      setRemoving(null);
    } catch (err) {
      setRemoving(null);
      toast.error(
        httpErrorInfo(err)?.status === 409
          ? conflictTitle(err)
          : describeError(err, 'Removing the knowledge source failed'),
      );
    }
  };

  const onTest = async (source: KnowledgeSourceEntry) => {
    setTestingId(source.id);
    try {
      const website = isWebsite(source);
      const result = await (website ? testWebsite : test).mutateAsync({ id: source.id });
      const message = `${source.name}: ${website ? describeWebsiteTestStatus(result.status) : describeTestStatus(result.status)}`;
      if (result.success) {
        toast.success(message);
      } else {
        toast.error(message);
      }
    } catch (err) {
      toast.error(describeError(err, 'The connection test could not run'));
    } finally {
      setTestingId(null);
    }
  };

  const onToggle = (source: KnowledgeSourceEntry) => {
    setEnabled.mutate({ id: source.id, enabled: source.disabledTime != null });
  };

  const columns: Column<KnowledgeSourceEntry>[] = [
    {
      key: 'name',
      sortKey: 'name',
      header: 'Name',
      render: (r) => (
        <div className="min-w-0">
          <div className="font-semibold text-text truncate">{r.name}</div>
          {r.rootPageId && (
            <div className="text-text-muted text-xs mt-0.5">
              Below page <span className="mono">{r.rootPageId}</span>
            </div>
          )}
        </div>
      ),
    },
    {
      key: 'site',
      header: 'Site or key',
      render: (r) =>
        isQuestionAnswers(r) || isUpload(r) ? (
          <span className="text-text-muted">–</span>
        ) : isPush(r) ? (
          <span className="block mono text-text-muted truncate" title="The key that names this source in the push API">
            {r.pushKey}
          </span>
        ) : (
          <span className="block mono text-text-muted truncate" title={r.baseUrl ?? undefined}>
            {siteHost(r.baseUrl ?? '')}
          </span>
        ),
    },
    {
      key: 'spaces',
      header: 'Spaces or API keys',
      render: (r) => {
        if (isQuestionAnswers(r) || isUpload(r)) {
          return <span className="text-text-muted">–</span>;
        }
        if (isWebsite(r)) {
          return (
            <span className="text-text-muted">
              {r.websiteMode === WebsiteReadMode.Sitemap ? 'Pages of the sitemap' : 'Pages below the address'}
            </span>
          );
        }
        if (!isPush(r)) {
          return <span className="mono">{r.spaceKeys.join(', ')}</span>;
        }
        return r.apiKeyIds.length > 0 ? (
          <span title="The ids of the API keys that may write to this source">
            Key ids <span className="mono">{r.apiKeyIds.join(', ')}</span>
          </span>
        ) : (
          <Pill tone="warn" title="Edit the source and name the API keys that may write to it.">
            No API key
          </Pill>
        );
      },
    },
    {
      key: 'labels',
      header: 'Labels',
      render: (r) => {
        if (isPush(r) || isQuestionAnswers(r) || isUpload(r) || isWebsite(r)) {
          return <span className="text-text-muted">–</span>;
        }
        return r.labelFilter.length > 0 ? (
          <span>{r.labelFilter.join(', ')}</span>
        ) : (
          <span className="text-text-muted">Any</span>
        );
      },
    },
    {
      key: 'documents',
      sortKey: 'documentCount',
      header: 'Documents',
      render: (r) => formatNumber(r.documentCount),
    },
    {
      key: 'audience',
      header: 'Audience',
      render: (r) =>
        r.audience === DocumentAudience.Project ? (
          <span className="text-text-muted">Project</span>
        ) : (
          <Pill tone={r.audience === DocumentAudience.Public ? 'warn' : 'info'}>{audienceLabel(r.audience)}</Pill>
        ),
    },
    {
      key: 'lastSync',
      header: 'Last sync',
      render: (r) => <LastSync source={r} liveState={liveSyncs[r.id] ?? null} />,
    },
    {
      key: 'state',
      header: 'State',
      render: (r) =>
        r.disabledTime == null ? (
          <Pill tone="ok">Enabled</Pill>
        ) : (
          <Pill title="Nothing is imported, and its documents are not given to agents or search until it is enabled again.">
            Disabled
          </Pill>
        ),
    },
    ...(canManage
      ? [
          {
            key: 'actions',
            header: '',
            render: (r: KnowledgeSourceEntry) => {
              const disabled = r.disabledTime != null;
              const push = isPush(r);
              const pairs = isQuestionAnswers(r);
              const uploads = isUpload(r);
              const website = isWebsite(r);
              const typeEnabled = uploads
                ? uploadsEnabled
                : pairs
                  ? questionAnswersEnabled
                  : push
                    ? pushEnabled
                    : website
                      ? websitesEnabled
                      : confluenceEnabled;
              if (!typeEnabled) {
                return <span className="text-xs text-text-muted">Turned off on this server</span>;
              }
              return (
                <div className="flex items-center justify-end gap-1">
                  {uploads && (
                    <Button
                      variant="ghost"
                      size="sm"
                      icon={<Files />}
                      title="Upload, replace and delete files"
                      aria-label={`Files of ${r.name}`}
                      onClick={() => setFilesOf(r)}
                    >
                      Files
                    </Button>
                  )}
                  {!pairs && !uploads && (
                    <Button
                      variant="ghost"
                      size="sm"
                      icon={<Pencil />}
                      title="Edit"
                      aria-label={`Edit ${r.name}`}
                      onClick={() => (push ? setEditingPush(r) : website ? setEditingWebsite(r) : setEditing(r))}
                    />
                  )}
                  {!push && !pairs && !uploads && (
                    <>
                      <Button
                        variant="ghost"
                        size="sm"
                        icon={<PlugZap />}
                        title={disabled ? 'Enable the source to test its connection' : 'Test connection'}
                        aria-label={`Test connection of ${r.name}`}
                        disabled={disabled || testingId === r.id}
                        aria-busy={testingId === r.id}
                        onClick={() => void onTest(r)}
                      />
                      <SyncButton projectId={projectId} source={r} onLiveState={setLiveSync} />
                    </>
                  )}
                  <Button
                    variant="ghost"
                    size="sm"
                    icon={<Users />}
                    title="Change who may read its documents"
                    aria-label={`Change audience of ${r.name}`}
                    onClick={() => setChangingAudience(r)}
                  />
                  <Button
                    variant="ghost"
                    size="sm"
                    icon={disabled ? <Power /> : <PowerOff />}
                    title={
                      disabled
                        ? 'Enable'
                        : 'Disable: nothing is imported, and its documents are not given to agents or search until it is enabled again'
                    }
                    aria-label={`${disabled ? 'Enable' : 'Disable'} ${r.name}`}
                    disabled={setEnabled.isPending}
                    onClick={() => onToggle(r)}
                  />
                  <Button
                    variant="ghost"
                    size="sm"
                    icon={<Trash2 />}
                    title={
                      syncRunning(r, liveSyncs[r.id])
                        ? 'Remove it once the sync has finished'
                        : 'Remove the knowledge source and its documents'
                    }
                    aria-label={`Remove ${r.name}`}
                    disabled={syncRunning(r, liveSyncs[r.id]) || remove.isPending}
                    onClick={() => setRemoving(r)}
                  />
                </div>
              );
            },
          },
        ]
      : []),
  ];

  return (
    <>
      {questionAnswersEnabled && <QuestionAnswers projectId={projectId} canCurate={canCurate} />}
      {suggestionsEnabled && canCurate && <KnowledgeSuggestions projectId={projectId} />}

      <CardBody className="flex flex-col gap-3">
        <div className="flex flex-wrap items-start justify-between gap-3">
          <div>
            <h3 className="m-0 text-sm font-semibold text-text">Knowledge sources</h3>
            <p className="m-0 mt-1 text-xs text-text-muted">
              {confluenceEnabled && 'Confluence spaces whose pages Beacon imports into this project. '}
              {websitesEnabled && 'Websites whose public pages Beacon imports. '}
              {pushEnabled && 'Push sources other systems write documents to through the API. '}
              {uploadsEnabled && 'Upload sources for Markdown and Word files. '}
              {questionAnswersEnabled && 'The source that holds the questions and answers, once there is one. '}
              Agents read the documents through the <span className="mono">get_documentation</span> tool.
            </p>
          </div>
          {canManage && (
            <div className="flex flex-wrap gap-2">
              {confluenceEnabled && (
                <Button size="sm" icon={<Plus />} onClick={() => setAdding(true)}>
                  Add knowledge source
                </Button>
              )}
              {websitesEnabled && (
                <Button size="sm" icon={<Plus />} onClick={() => setAddingWebsite(true)}>
                  Add website
                </Button>
              )}
              {pushEnabled && (
                <Button size="sm" icon={<Plus />} onClick={() => setAddingPush(true)}>
                  Add push source
                </Button>
              )}
              {uploadsEnabled && (
                <Button size="sm" icon={<Plus />} onClick={() => setAddingUpload(true)}>
                  Add upload source
                </Button>
              )}
            </div>
          )}
        </div>
        {!canManage && <p className="m-0 text-xs text-text-muted">{KNOWLEDGE_SOURCE_MANAGERS_NOTE}</p>}
      </CardBody>

      {sources.isError ? (
        <CardBody>
          <EmptyState
            icon={<AlertTriangle />}
            title="The knowledge sources could not be loaded"
            description={describeError(sources.error, 'Reload the page to try again.')}
          />
        </CardBody>
      ) : (
        <CardBody flush>
          <DataTable
            columns={columns}
            rows={sources.items}
            {...sources.tableProps}
            rowKey={(r) => r.id}
            gridTemplate={
              canManage ? '1.4fr 1.2fr 1fr 0.9fr 0.7fr 0.9fr 1.6fr 0.7fr 306px' : '1.4fr 1.2fr 1fr 0.9fr 0.7fr 0.9fr 1.6fr 0.7fr'
            }
            ariaLabel="Knowledge sources"
            empty={
              <EmptyState
                icon={<Library />}
                title="No knowledge sources yet"
                description={
                  !confluenceEnabled && websitesEnabled
                    ? canManage
                      ? 'Add a website to import its public pages into this project.'
                      : 'Nobody has added a knowledge source to this project yet.'
                    : !confluenceEnabled && uploadsEnabled
                    ? canManage
                      ? 'Add an upload source to upload Markdown and Word files to this project.'
                      : 'Nobody has added a knowledge source to this project yet.'
                    : !confluenceEnabled && !pushEnabled
                    ? 'The first question added to this project creates one.'
                    : !confluenceEnabled
                    ? canManage
                      ? 'Add a push source to let another system write documents into this project.'
                      : 'Nobody has added a push source to this project yet.'
                    : canManage
                      ? 'Add a Confluence site to import its pages into this project.'
                      : 'Nobody has added a Confluence site to this project yet.'
                }
              />
            }
          />
        </CardBody>
      )}

      {canManage && (
        <ConfirmDialog
          open={removing != null}
          title="Remove knowledge source"
          message={
            removing && isQuestionAnswers(removing) ? (
              <>
                Remove <strong>{removing.name}</strong>? Every question and answer of this project is removed (its text is
                wiped, and agents no longer get it). This cannot be undone.
              </>
            ) : removing && isPush(removing) ? (
              <>
                Remove <strong>{removing.name}</strong>? Its documents are removed from Beacon (their text is wiped, and
                agents no longer get them) and its API keys can no longer write here. This cannot be undone. The keys
                themselves are not changed.
              </>
            ) : removing && isWebsite(removing) ? (
              <>
                Remove <strong>{removing.name}</strong>? Its pages are removed from Beacon (their text is wiped, and
                agents no longer get them). This cannot be undone. The website itself is not changed, and you can add it
                again under the same name.
              </>
            ) : removing && isUpload(removing) ? (
              <>
                Remove <strong>{removing.name}</strong>? Its documents are removed from Beacon (their text is wiped, and
                agents no longer get them). This cannot be undone.
              </>
            ) : removing ? (
              <>
                Remove <strong>{removing.name}</strong>? Its pages are removed from Beacon (their text is wiped, and
                agents no longer get them) and its stored credentials are wiped. This cannot be undone. Confluence
                itself is not changed, and you can add the source again under the same name.
              </>
            ) : (
              ''
            )
          }
          confirmLabel="Remove"
          destructive
          busy={remove.isPending}
          onConfirm={() => void onConfirmRemove()}
          onCancel={() => setRemoving(null)}
        />
      )}

      {canManage && (
        <KnowledgeSourceAudienceDialog
          projectId={projectId}
          source={changingAudience && (sources.data?.items.find((x) => x.id === changingAudience.id) ?? changingAudience)}
          onClose={() => setChangingAudience(null)}
          onStale={() => sources.refetch()}
        />
      )}

      {canManage && (
        <KnowledgeSourceDialog
          open={adding || editing != null}
          projectId={projectId}
          source={editing}
          onClose={() => {
            setAdding(false);
            setEditing(null);
          }}
        />
      )}

      {canManage && websitesEnabled && (
        <WebsiteSourceDialog
          open={addingWebsite || editingWebsite != null}
          projectId={projectId}
          source={editingWebsite}
          onClose={() => {
            setAddingWebsite(false);
            setEditingWebsite(null);
          }}
        />
      )}

      {canManage && uploadsEnabled && (
        <>
          <AddUploadSourceDialog open={addingUpload} projectId={projectId} onClose={() => setAddingUpload(false)} />
          {filesOf != null && (
            <UploadedFilesDialog
              key={filesOf.id}
              projectId={projectId}
              source={sources.data?.items.find((x) => x.id === filesOf.id) ?? filesOf}
              onClose={() => setFilesOf(null)}
            />
          )}
        </>
      )}

      {canManage && pushEnabled && (
        <PushSourceDialog
          open={addingPush || editingPush != null}
          projectId={projectId}
          source={editingPush}
          onClose={() => {
            setAddingPush(false);
            setEditingPush(null);
          }}
        />
      )}
    </>
  );
}

/**
 * Starts a sync of one source and follows it until it finishes (JobStatusChanged, or a read every two seconds), then
 * reads the list and the imported documents again.
 */
function SyncButton({
  projectId,
  source,
  onLiveState,
}: {
  projectId: number;
  source: KnowledgeSourceEntry;
  onLiveState: (id: number, state: BackgroundTaskState | null) => void;
}) {
  const start = useStartKnowledgeSourceSync();
  const [ticket, setTicket] = useState<BackgroundTaskTicket | null>(null);
  const task = useKnowledgeSourceSyncStatus(source.id, ticket);
  const queryClient = useQueryClient();
  const finished = isBackgroundTaskFinished(task.status?.state) ? task.status : null;
  const readFailed = ticket != null && task.error != null;

  useEffect(() => {
    if (ticket == null || (finished == null && !readFailed)) {
      return;
    }
    void queryClient.invalidateQueries({
      queryKey: ['projects', projectId, 'knowledge-sources'],
    });
    void queryClient.invalidateQueries({
      queryKey: ['projects', projectId, 'imported-documents'],
    });
    if (finished?.state === BackgroundTaskState.Succeeded) {
      const skipped = finished.warningCount ?? 0;
      if (skipped > 0) {
        toast.warning(
          `${source.name} synced with ${skipped} ${skipped === 1 ? 'notice' : 'notices'}. Some pages were left out or the run did not finish; sync again to continue. Details are in the security audit.`,
        );
      } else {
        toast.success(`${source.name} synced`);
      }
    } else if (finished != null) {
      toast.error(describeSyncFailure(finished, source.type));
    } else {
      toast.error(SYNC_PROGRESS_UNKNOWN);
    }
    setTicket(null);
  }, [ticket, finished, readFailed, task.error, projectId, source.name, source.type, queryClient]);

  const syncing = ticket != null || start.isPending;
  const liveState = !syncing
    ? null
    : task.state === BackgroundTaskState.Running
      ? BackgroundTaskState.Running
      : BackgroundTaskState.Queued;
  const onLiveStateRef = useRef(onLiveState);
  onLiveStateRef.current = onLiveState;
  useEffect(() => {
    onLiveStateRef.current(source.id, liveState);
  }, [source.id, liveState]);
  useEffect(() => () => onLiveStateRef.current(source.id, null), [source.id]);

  const label = !syncing ? 'Sync now' : task.state === BackgroundTaskState.Running ? 'Syncing…' : 'Sync queued…';
  const disabled = source.disabledTime != null;

  const onClick = async () => {
    try {
      setTicket(await start.mutateAsync(source.id));
    } catch (err) {
      toast.error(
        httpErrorInfo(err)?.status === 429 ? SYNC_ALREADY_RUNNING : describeError(err, 'The sync could not start'),
      );
    }
  };

  return (
    <Button
      variant="ghost"
      size="sm"
      onClick={() => void onClick()}
      disabled={syncing || disabled}
      aria-busy={syncing}
      aria-label={syncing ? `${label} ${source.name}` : `Sync ${source.name} now`}
      title={disabled ? 'Enable the source to sync it' : undefined}
      icon={<RefreshCw className={syncing ? 'animate-spin' : undefined} />}
    >
      {label}
    </Button>
  );
}

/** Whether a sync of the source is queued or running, as stored or as followed live in this page. */
function syncRunning(source: KnowledgeSourceEntry, liveState: BackgroundTaskState | undefined): boolean {
  return (
    liveState != null ||
    source.lastSyncState === BackgroundTaskState.Queued ||
    source.lastSyncState === BackgroundTaskState.Running
  );
}

/** The server's own title of a 409 problem document. */
function conflictTitle(err: unknown): string {
  try {
    const title = (JSON.parse(httpErrorInfo(err)?.body ?? '') as { title?: string }).title;
    if (title) {
      return title;
    }
  } catch {
    // not a problem document: fall through
  }
  return describeError(err, REMOVE_BLOCKED_BY_SYNC);
}
