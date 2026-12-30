import { useState } from 'react';
import { ChevronDown, ExternalLink } from 'lucide-react';
import { Pill, SkeletonLines } from '@/components/beacon';
import { cn } from '@/lib/utils';
import { DocumentIndexingState } from '@/lib/enums';
import { formatRelativeTime } from '@/lib/format';
import { DocSectionContent } from './DocSectionContent';
import { useImportedDocumentQuery, type ImportedDocumentSummaryEntry } from './queries';

interface ImportedDocumentsSectionProps {
  projectId: number;
  documents: ImportedDocumentSummaryEntry[];
  /** The list could not be loaded: said here, without hiding the generated documentation next to it. */
  isError: boolean;
}

/**
 * A knowledge source's page link is text from an external system: only an absolute https URL of printable ASCII without
 * the characters a URL must escape (the server's own rule) is linked; anything else is left out.
 */
export function pageLinkOf(sourceUrl: string | null | undefined): string | null {
  if (!sourceUrl || !/^[\x21-\x7e]+$/.test(sourceUrl) || /["<>`{}|^\\]/.test(sourceUrl)) {
    return null;
  }
  try {
    return new URL(sourceUrl).protocol === 'https:' ? sourceUrl : null;
  } catch {
    return null;
  }
}

/**
 * The documents imported into the project — shipped by the host application (`ExposeDocs`) or synced from a knowledge
 * source — which agents read through the `get_documentation` tool. Each opens on demand: its content is read only then.
 * A document that is not embedded yet says so. A knowledge source's document also shows its version, when it last changed there and a link to the page.
 */
export function ImportedDocumentsSection({ projectId, documents, isError }: ImportedDocumentsSectionProps) {
  const [openId, setOpenId] = useState<number | null>(null);

  return (
    <section>
      <h3 className="m-0 mb-1 text-sm font-semibold text-text">Imported documents</h3>
      <p className="text-text-muted text-xs mb-3">
        Shipped by the host application or synced from a knowledge source; agents read them through the{' '}
        <span className="mono">get_documentation</span> tool.
      </p>
      {isError ? (
        <p className="m-0 text-xs text-crit">The imported documents could not be loaded.</p>
      ) : (
        <ul className="m-0 p-0 list-none flex flex-col gap-2">
          {documents.map(x => {
            const open = openId === x.id;
            return (
              <li key={x.id} className="border border-border rounded-md">
                <button
                  type="button"
                  aria-expanded={open}
                  onClick={() => setOpenId(open ? null : x.id)}
                  className="w-full flex items-center gap-3 px-3 py-2 text-left hover:bg-surface-2"
                >
                  <span className="flex-1 min-w-0">
                    <span className="block text-sm font-medium text-text truncate">{x.title}</span>
                    <span className="block mono text-2xs text-text-subtle truncate">{x.path}</span>
                  </span>
                  {x.indexing === DocumentIndexingState.Pending && (
                    <Pill tone="info" title="Search finds it by its words only until it is indexed.">Indexing pending</Pill>
                  )}
                  <span className="text-2xs text-text-muted shrink-0">Imported {formatRelativeTime(x.importedTime)}</span>
                  <ChevronDown className={cn('size-3.5 shrink-0 text-text-subtle transition-transform', open && 'rotate-180')} />
                </button>
                {x.knowledgeSourceId != null && <KnowledgeSourcePageLine document={x} />}
                {open && (
                  <div className="border-t border-border px-3 py-3">
                    <ImportedDocumentBody projectId={projectId} documentId={x.id} />
                  </div>
                )}
              </li>
            );
          })}
        </ul>
      )}
    </section>
  );
}

/** A knowledge source's document: its version, when it last changed in the source, and the page link when it is safe. */
function KnowledgeSourcePageLine({ document }: { document: ImportedDocumentSummaryEntry }) {
  const link = pageLinkOf(document.sourceUrl);
  return (
    <div className="flex flex-wrap items-center gap-x-3 gap-y-1 px-3 pb-2 text-2xs text-text-muted">
      {document.sourceVersion && <span>Version {document.sourceVersion}</span>}
      {document.sourceModifiedTime && (
        <span title={document.sourceModifiedTime}>Changed {formatRelativeTime(document.sourceModifiedTime)}</span>
      )}
      {link && (
        <a
          href={link}
          target="_blank"
          rel="noopener noreferrer"
          aria-label={`Open the page of ${document.title} (opens in a new tab)`}
          className="inline-flex items-center gap-1 text-brand-600 dark:text-brand-300 hover:underline"
        >
          Open the page <ExternalLink className="size-3" aria-hidden />
        </a>
      )}
    </div>
  );
}

function ImportedDocumentBody({ projectId, documentId }: { projectId: number; documentId: number }) {
  const { data, isLoading, isError } = useImportedDocumentQuery(projectId, documentId);

  if (isLoading) {
    return <SkeletonLines lines={2} label="Loading document" className="p-0" />;
  }

  if (isError || !data) {
    return <span className="text-xs text-crit">The document could not be loaded.</span>;
  }

  return <DocSectionContent content={data.content} />;
}
