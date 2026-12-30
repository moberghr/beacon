import { useState } from 'react';
import { AlertTriangle, BookOpen } from 'lucide-react';
import { Button, CardBody, Pill, SkeletonLines } from '@/components/beacon';
import { EmptyState } from '@/components/data/EmptyState';
import { formatNumber, formatRelativeTime, formatDateTime } from '@/lib/format';
import { useImportedDocumentsQuery, useProjectDocumentationQuery, type ProjectDocSectionEntry } from './queries';
import { EditDocumentationSectionDialog } from './EditDocumentationSectionDialog';
import { DocumentationToolbar } from './DocumentationToolbar';
import { InstructDocumentationDialog } from './InstructDocumentationDialog';
import { DocSectionContent } from './DocSectionContent';
import { ImportedDocumentsSection } from './ImportedDocumentsSection';

export default function DocumentationTab({ projectId, canCurateHere }: { projectId: number; canCurateHere: boolean }) {
  const { data, isLoading, isError, error } = useProjectDocumentationQuery(projectId);
  // The documents the host imported (ExposeDocs) are the project's documentation too: the MCP gateway's only kind.
  const imported = useImportedDocumentsQuery(projectId);
  const [editing, setEditing] = useState<ProjectDocSectionEntry | null>(null);
  const [instructing, setInstructing] = useState<ProjectDocSectionEntry | null>(null);

  if (isLoading || imported.isLoading) {
    return <CardBody><SkeletonLines lines={3} label="Loading documentation" className="p-0" /></CardBody>;
  }

  const importedDocuments = imported.data ?? [];
  const importedSection = (imported.isError || importedDocuments.length > 0) && (
    <ImportedDocumentsSection projectId={projectId} documents={importedDocuments} isError={imported.isError} />
  );

  // A failed load of the generated documentation does not hide the imported documents.
  if (isError) {
    return (
      <CardBody>
        <EmptyState
          icon={<AlertTriangle />}
          title="Failed to load documentation"
          description={error instanceof Error ? error.message : 'Unknown error'}
        />
        {importedSection}
      </CardBody>
    );
  }

  const latest = data?.latest;
  if (!latest) {
    return (
      <CardBody>
        <DocumentationToolbar projectId={projectId} latestId={null} canGenerate={canCurateHere && data?.canCurate === true} />
        {importedSection || (
          <EmptyState
            icon={<BookOpen />}
            title="No documentation generated yet"
            description="Documentation will appear here once generated for this project."
          />
        )}
      </CardBody>
    );
  }

  const sections = latest.sections.toSorted((a, b) => a.sortOrder - b.sortOrder);
  // Editing a section or regenerating the documentation changes what every caller's prompts are grounded on: a project
  // admin's (or an Admin's) to do.
  const canCurate = canCurateHere && data?.canCurate === true;

  return (
    <>
      <CardBody>
        <DocumentationToolbar projectId={projectId} latestId={latest.id} canGenerate={canCurate} />
        <div className="text-text-muted text-xs mb-4">
          Generated <strong className="text-text">{formatRelativeTime(latest.generatedAt)}</strong>
          {' '}by <span className="mono">{latest.generatedByModel}</span>
          {', '}
          {formatNumber(latest.tablesAnalyzed)} tables, {formatNumber(latest.codeReferencesAnalyzed)} code refs
          {', '}
          {formatNumber(latest.inputTokens + latest.outputTokens)} tokens
          {', '}
          {formatDateTime(latest.generatedAt)}
        </div>
        {!canCurate && (
          <p className="text-text-muted text-xs mb-4">
            Only a project admin of this project (or an Admin) edits or regenerates its documentation.
          </p>
        )}

        <div className="flex flex-col gap-6">
          {sections.map(section => (
            <section key={section.id}>
              <header className="flex items-center justify-between mb-2">
                <div className="flex items-center gap-2">
                  <h3 className="m-0 text-sm font-semibold text-text">{section.title}</h3>
                  {section.editedTime && (
                    <Pill tone="info" title={`Edited ${formatDateTime(section.editedTime)}. Regenerating keeps this section, unless it may list data values and Beacon:Mcp:ForbidRowDataToLlm is on.`}>
                      Curated
                    </Pill>
                  )}
                </div>
                {canCurate && (
                  <div className="flex items-center gap-1">
                    <Button
                      variant="ghost"
                      onClick={() => setInstructing(section)}
                      aria-label={`Change ${section.title} with an instruction`}
                    >
                      Instruct
                    </Button>
                    <Button
                      variant="ghost"
                      onClick={() => setEditing(section)}
                      aria-label={`Edit ${section.title}`}
                    >
                      Edit
                    </Button>
                  </div>
                )}
              </header>
              <DocSectionContent content={section.content} />
            </section>
          ))}
          {importedSection}
        </div>
      </CardBody>

      <EditDocumentationSectionDialog
        open={editing !== null}
        section={editing}
        projectId={projectId}
        onClose={() => setEditing(null)}
      />
      <InstructDocumentationDialog
        open={instructing !== null}
        section={instructing}
        projectId={projectId}
        onClose={() => setInstructing(null)}
      />
    </>
  );
}
