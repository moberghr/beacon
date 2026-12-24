import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { toast } from 'sonner';
import { AlertTriangle, FileText, Trash2, Upload } from 'lucide-react';
import { Banner, Button, Field, Input } from '@/components/beacon';
import { DataTable, type Column } from '@/components/data/DataTable';
import { EmptyState } from '@/components/data/EmptyState';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { Dialog } from '@/components/ui/Dialog';
import type { BackgroundTaskStatus, BackgroundTaskTicket } from '@/api/generated/beacon-api';
import { describeError, httpErrorInfo } from '@/lib/api';
import { BackgroundTaskState, DocumentAudience } from '@/lib/enums';
import { formatDateTime, formatNumber, formatRelativeTime } from '@/lib/format';
import { isBackgroundTaskFinished } from '@/lib/useBackgroundTask';
import {
  useCreateUploadSource,
  useDeleteUploadedDocument,
  useDocumentUploadStatus,
  useUploadDocument,
  useUploadedDocuments,
  type KnowledgeSourceEntry,
  type UploadedDocumentEntry,
} from './queries';

/** At most this many characters in a name, as the server stores it. */
const MAX_NAME_LENGTH = 200;

/** Said when the upload's progress cannot be read after retries: the file may still be read. */
const UPLOAD_PROGRESS_UNKNOWN = 'Could not read the upload progress. Close this window and look at the list again in a minute.';

/** Why a file did not become a document, by the code of its task. */
export function describeUploadFailure(status: Pick<BackgroundTaskStatus, 'failureCode'>): string {
  switch (status.failureCode) {
    case 'pdf_not_supported':
      return 'PDF files are not supported yet. Upload a Markdown or Word (.docx) file.';
    case 'file_type_not_supported':
      return 'Only Markdown (.md, .markdown) and Word (.docx) files can be uploaded.';
    case 'file_unreadable':
      return 'The file cannot be read: it is damaged, or not what its name says.';
    case 'file_encrypted':
      return 'The file is password-protected or in the old .doc format. Save it as a .docx without a password.';
    case 'file_has_macros':
      return 'The file holds macros. Save it as a plain .docx.';
    case 'no_text':
      return 'The file holds no text to read. A scanned page is an image, not text.';
    case 'unpacked_too_large':
      return 'The Word document is too large once unpacked. Split it into several files.';
    case 'text_too_large':
    case 'too_many_chunks':
    case 'chunks_too_large':
      return 'The file holds too much text for one document. Split it into several files.';
    case 'source_full':
      return 'The source is full. Delete documents you no longer need, or ask an administrator to raise its limits.';
    case 'document_exists':
      return 'The source already holds a document with this file name.';
    case 'file_name_conflict':
      return 'This file name is too close to that of another document in the source, or of one deleted from it. Rename the file and upload it again.';
    case 'source_unavailable':
      return 'The source was disabled or removed meanwhile, or uploads were turned off.';
    case 'audience_changed':
      return 'Who can read this source changed. Check who will read the file, then upload it again.';
    case 'extraction_timeout':
      return 'Reading the file took too long. Split it into several files.';
    case 'forbidden':
      return 'You may no longer upload files to this project.';
    default:
      return 'The file could not be read. Try again later; if it keeps failing, ask your administrator to check the server log.';
  }
}

/** Who will be able to read an uploaded document, by the source's audience. */
function readersOf(audience: DocumentAudience): string {
  switch (audience) {
    case DocumentAudience.Public:
      return 'This source is public: anyone will be able to read the document through what is connected to this project, such as an assistant on your website.';
    case DocumentAudience.SignedIn:
      return 'This source is open to signed-in users: people who may not read this project will be able to read the document too.';
    default:
      return 'People and agents who can read this project will be able to read the document.';
  }
}

/** The code a refusal carries in its problem document, when it has one. */
function refusalCode(err: unknown): string | null {
  try {
    return (JSON.parse(httpErrorInfo(err)?.body ?? '') as { code?: string }).code ?? null;
  } catch {
    return null;
  }
}

/** Adds an upload source: only its name. Files are uploaded to it from its row. */
export function AddUploadSourceDialog({ open, projectId, onClose }: { open: boolean; projectId: number; onClose: () => void }) {
  const [name, setName] = useState('');
  const [nameError, setNameError] = useState<string | null>(null);
  const [saveError, setSaveError] = useState<string | null>(null);
  const create = useCreateUploadSource(projectId);

  useEffect(() => {
    if (open) {
      setName('');
      setNameError(null);
      setSaveError(null);
    }
  }, [open]);

  const onSubmit = async (event: FormEvent) => {
    event.preventDefault();
    const trimmed = name.trim();
    setNameError(trimmed === '' ? 'Enter a name.' : null);
    if (trimmed === '') {
      return;
    }
    setSaveError(null);
    try {
      await create.mutateAsync({ name: trimmed });
      onClose();
    } catch (err) {
      setSaveError(describeError(err, 'Adding the upload source failed'));
    }
  };

  return (
    <Dialog
      open={open}
      onClose={onClose}
      size="md"
      title="Add an upload source"
      sub="A place for Markdown and Word files. Agents read their text as documentation of this project."
      footer={
        <>
          <Button type="button" onClick={onClose} disabled={create.isPending}>
            Cancel
          </Button>
          <Button type="submit" form="upload-source-form" variant="primary" disabled={create.isPending}>
            {create.isPending ? 'Saving…' : 'Add source'}
          </Button>
        </>
      }
    >
      <form id="upload-source-form" onSubmit={onSubmit} noValidate>
        <Field label="Name" htmlFor="us-name" hint="All files of a source have the same readers. Add another source for files with other readers.">
          <Input id="us-name" value={name} onChange={(e) => setName(e.target.value)} aria-invalid={nameError != null} maxLength={MAX_NAME_LENGTH} />
          {nameError && <span className="text-xs text-crit">{nameError}</span>}
        </Field>
      </form>
      {saveError != null && (
        <Banner className="mt-4" tone="crit" icon={<AlertTriangle />} title="The upload source was not saved" sub={saveError} />
      )}
    </Dialog>
  );
}

interface UploadedFilesDialogProps {
  projectId: number;
  /** The source whose files are shown. */
  source: KnowledgeSourceEntry;
  onClose: () => void;
}

/**
 * The files of an upload source, for whoever manages it: uploads one and follows it until its text is stored or refused,
 * lists the documents, and deletes one. A file name the source already holds is replaced only after a second press that
 * says so. A file goes only to the readers the dialog named when it was chosen: when the source is open to others by then,
 * it asks again. It stays open while a file is read: only it knows of the upload, and would say why a file was refused or
 * what was left out of it.
 */
export function UploadedFilesDialog({ projectId, source, onClose }: UploadedFilesDialogProps) {
  const disabled = source.disabledTime != null;
  const queryClient = useQueryClient();
  const documents = useUploadedDocuments(projectId, source.id);
  const upload = useUploadDocument(source.id);
  const remove = useDeleteUploadedDocument(projectId, source.id);
  const input = useRef<HTMLInputElement>(null);
  const [file, setFile] = useState<File | null>(null);
  const [asksReplace, setAsksReplace] = useState(false);
  const [confirmedAudience, setConfirmedAudience] = useState(source.audience);
  const [replacing, setReplacing] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [ticket, setTicket] = useState<BackgroundTaskTicket | null>(null);
  const [deleting, setDeleting] = useState<UploadedDocumentEntry | null>(null);
  const task = useDocumentUploadStatus(source.id, ticket);
  const finished = isBackgroundTaskFinished(task.status?.state) ? task.status : null;
  const readFailed = ticket != null && task.error != null;
  const busy = upload.isPending || ticket != null;
  const asksAudience = file != null && !busy && source.audience !== confirmedAudience;

  useEffect(() => {
    if (ticket == null || (finished == null && !readFailed)) {
      return;
    }
    setTicket(null);
    void queryClient.invalidateQueries({ queryKey: ['projects', projectId, 'knowledge-sources'] });
    void queryClient.invalidateQueries({ queryKey: ['projects', projectId, 'imported-documents'] });
    if (finished?.state === BackgroundTaskState.Succeeded) {
      const leftOut = finished.warningCount ?? 0;
      if (leftOut > 0) {
        toast.warning(
          `${file?.name ?? 'The file'} uploaded. ${leftOut} ${leftOut === 1 ? 'part was' : 'parts were'} left out: only visible text is read, not images, formulas, comments or footnotes.`,
        );
      } else {
        toast.success(`${file?.name ?? 'The file'} uploaded`);
      }
      setFile(null);
      if (input.current) {
        input.current.value = '';
      }
    } else if (finished?.failureCode === 'document_exists') {
      setAsksReplace(true);
    } else {
      setError(finished != null ? describeUploadFailure(finished) : UPLOAD_PROGRESS_UNKNOWN);
    }
  }, [ticket, finished, readFailed, file, projectId, queryClient]);

  const send = async (replace: boolean, audience = confirmedAudience) => {
    if (file == null) {
      setError('Choose a file.');
      return;
    }
    setError(null);
    setAsksReplace(false);
    setReplacing(replace);
    setConfirmedAudience(audience);
    try {
      setTicket(await upload.mutateAsync({ file, replace, expectedAudience: audience }));
    } catch (err) {
      const code = refusalCode(err);
      if (code === 'document_exists') {
        setAsksReplace(true);
      } else if (code === 'audience_changed') {
        setError(describeUploadFailure({ failureCode: code }));
        await queryClient.invalidateQueries({ queryKey: ['projects', projectId, 'knowledge-sources'] });
      } else if (httpErrorInfo(err)?.status === 413) {
        setError('The file is too large for this server.');
      } else {
        setError(describeError(err, 'Uploading the file failed'));
      }
    }
  };

  const onConfirmDelete = async () => {
    if (deleting == null) {
      return;
    }
    try {
      await remove.mutateAsync(deleting.id);
    } catch (err) {
      toast.error(describeError(err, 'Deleting the document failed'));
    }
    setDeleting(null);
  };

  const columns: Column<UploadedDocumentEntry>[] = [
    {
      key: 'fileName',
      sortKey: 'fileName',
      header: 'File',
      render: (r) => (
        <div className="min-w-0">
          <div className="truncate font-medium text-text" title={r.fileName}>
            {r.fileName}
          </div>
          <div className="mt-0.5 truncate text-xs text-text-muted" title={r.title}>
            {r.title}
          </div>
        </div>
      ),
    },
    {
      key: 'size',
      sortKey: 'contentBytes',
      header: 'Text',
      render: (r) => (r.contentBytes == null ? '–' : `${formatNumber(Math.max(1, Math.round(r.contentBytes / 1024)))} KB`),
    },
    {
      key: 'uploaded',
      sortKey: 'uploadedTime',
      header: 'Uploaded',
      render: (r) => (
        <span className="text-text-muted" title={formatDateTime(r.uploadedTime)}>
          {formatRelativeTime(r.uploadedTime)}
        </span>
      ),
    },
    {
      key: 'actions',
      header: '',
      render: (r) => (
        <Button
          variant="ghost"
          size="sm"
          icon={<Trash2 />}
          title="Delete"
          aria-label={`Delete ${r.fileName}`}
          disabled={busy}
          onClick={() => setDeleting(r)}
        />
      ),
    },
  ];

  return (
    <>
      <Dialog
        open
        onClose={onClose}
        closable={!busy}
        size="lg"
        title={`Files of ${source.name}`}
        sub="Beacon keeps the text of a file, not the file."
        footer={
          <>
            {busy && (
              <span role="status" className="mr-auto text-xs text-text-muted">
                Keep this window open until the file has been read.
              </span>
            )}
            <Button type="button" onClick={onClose} disabled={busy}>
              Close
            </Button>
          </>
        }
      >
        <form
          className="mb-4 flex flex-col gap-3"
          onSubmit={(event) => {
            event.preventDefault();
            void send(false);
          }}
        >
          <Field label="File" htmlFor="us-file" hint="Markdown (.md, .markdown) or Word (.docx). Do not upload secrets or personal data.">
            <Input
              id="us-file"
              ref={input}
              type="file"
              accept=".md,.markdown,.docx"
              disabled={busy || disabled}
              onChange={(e) => {
                setFile(e.target.files?.[0] ?? null);
                setError(null);
                setAsksReplace(false);
                setReplacing(false);
                setConfirmedAudience(source.audience);
              }}
            />
          </Field>
          <p className="m-0 text-xs text-text-muted">
            {disabled ? 'This source is disabled: enable it to upload files and to see its documents.' : readersOf(source.audience)}
          </p>
          {asksAudience ? (
            <Banner
              tone="warn"
              icon={<AlertTriangle />}
              title="Who can read this source changed"
              sub={`${readersOf(source.audience)} Upload ${file.name}${replacing || asksReplace ? ' and replace the document with this name' : ''}?`}
              actions={
                <Button type="button" size="sm" variant="danger" onClick={() => void send(replacing || asksReplace, source.audience)}>
                  Upload for these readers
                </Button>
              }
            />
          ) : asksReplace && file != null ? (
            <Banner
              tone="warn"
              icon={<AlertTriangle />}
              title={`Replace ${file.name}?`}
              sub="The source already holds a document with this file name. Its text is overwritten and cannot be brought back."
              actions={
                <Button type="button" size="sm" variant="danger" disabled={busy} onClick={() => void send(true)}>
                  Replace
                </Button>
              }
            />
          ) : (
            <div>
              <Button type="submit" variant="primary" size="sm" icon={<Upload />} disabled={busy || disabled || file == null} aria-busy={busy}>
                {busy ? 'Reading the file…' : 'Upload'}
              </Button>
            </div>
          )}
          {error != null && <Banner tone="crit" icon={<AlertTriangle />} title="The file was not uploaded" sub={error} />}
        </form>

        {documents.isError ? (
          <EmptyState
            icon={<AlertTriangle />}
            title="The documents could not be loaded"
            description={describeError(documents.error, 'Close this window and try again.')}
          />
        ) : (
          <DataTable
            columns={columns}
            rows={documents.items}
            {...documents.tableProps}
            rowKey={(r) => r.id}
            gridTemplate="2.4fr 0.6fr 0.9fr 60px"
            ariaLabel="Uploaded documents"
            empty={
              <EmptyState
                icon={<FileText />}
                title={disabled ? 'Not shown while the source is disabled' : 'No documents yet'}
                description={disabled ? 'Its documents are kept, and not given to agents or search.' : 'Upload a file to add the first one.'}
              />
            }
          />
        )}
      </Dialog>

      <ConfirmDialog
        open={deleting != null}
        title="Delete document"
        message={
          deleting ? (
            <>
              Delete <strong>{deleting.fileName}</strong>? Its text is wiped and agents no longer get it. This cannot be undone.
            </>
          ) : (
            ''
          )
        }
        confirmLabel="Delete"
        destructive
        busy={remove.isPending}
        onConfirm={() => void onConfirmDelete()}
        onCancel={() => setDeleting(null)}
      />
    </>
  );
}
