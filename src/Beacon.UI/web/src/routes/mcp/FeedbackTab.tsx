import { useState } from 'react';
import { Button, Pill, Seg, SkeletonLines } from '@/components/beacon';
import { tableStyles } from '@/components/data/tableStyles';
import { Dialog } from '@/components/ui/Dialog';
import { EmptyState } from '@/components/data/EmptyState';
import { Pager } from '@/components/data/Pager';
import { formatDateTime } from '@/lib/format';
import { showHiddenCharacters } from '@/lib/hiddenCharacters';
import { GlossaryTermDialog } from '../glossary/GlossaryTermDialog';
import { ProjectPicker } from '../projects/ProjectPicker';
import { ContentBlock, Fact } from './LearningDetailModals';
import { FEEDBACK_REASON_LABEL, VERDICT_CORRECT, useQueryFeedbackList, type QueryFeedbackItem } from './queries';

const NOT_RECORDED = 'Not recorded';

type VerdictFilter = '' | '1' | '2';

const VERDICT_OPTIONS: { value: VerdictFilter; label: string }[] = [
  { value: '', label: 'All' },
  { value: '2', label: 'Incorrect' },
  { value: '1', label: 'Correct' },
];

const DEFINITION_MAX = 4000;

/** What a glossary term made from a rated answer starts with: the rater's note, then the corrected SQL as an example. */
export function glossaryDefinitionFrom(item: QueryFeedbackItem): string {
  const parts: string[] = [];
  if (item.note != null && item.note.trim() !== '') {
    parts.push(item.note.trim());
  }
  if (item.correctedSql != null && item.correctedSql.trim() !== '') {
    parts.push(`Corrected SQL from the feedback:\n${item.correctedSql.trim()}`);
  }
  return parts.join('\n\n').slice(0, DEFINITION_MAX);
}

function VerdictPill({ item }: { item: QueryFeedbackItem }) {
  return item.verdict === VERDICT_CORRECT ? <Pill tone="ok">Correct</Pill> : <Pill tone="crit">Incorrect</Pill>;
}

/**
 * Admin only. Every answer rated through feedback, correct or incorrect, newest first, with the reason, the note and
 * the corrected SQL the rater sent. A correct verdict is promoted from the golden candidates tab; an incorrect one is
 * only left out of pattern learning, so this is where its corrected SQL can be read, and where its note can be turned
 * into a glossary term of the answer's project: the lasting rule a verdict itself never sets.
 */
export function FeedbackTab() {
  const feedback = useQueryFeedbackList(true);
  const [projectLabel, setProjectLabel] = useState<string | null>(null);
  const [viewing, setViewing] = useState<QueryFeedbackItem | null>(null);
  const [glossaryFrom, setGlossaryFrom] = useState<QueryFeedbackItem | null>(null);

  const projectFilter = feedback.filters.projectId;
  const projectId = projectFilter === '' ? null : Number(projectFilter);

  return (
    <>
      <p className="m-0 mb-3 text-sm text-text-muted">
        Every answer a caller rated. An incorrect answer is left out of pattern learning; its corrected SQL is kept here and
        changes nothing by itself. To make a note a lasting rule, open the feedback and create a glossary term from it.
      </p>
      <div className="mb-3 flex flex-wrap items-center gap-2">
        <ProjectPicker
          value={projectId}
          selectedLabel={projectLabel ?? undefined}
          clearLabel="All projects"
          ariaLabel="Feedback project"
          onSelect={x => {
            setProjectLabel(x?.name ?? null);
            feedback.setFilter('projectId', x ? String(x.id) : '');
          }}
        />
        <Seg
          ariaLabel="Feedback verdict"
          options={VERDICT_OPTIONS}
          value={feedback.filters.verdict as VerdictFilter}
          onChange={x => feedback.setFilter('verdict', x)}
        />
      </div>
      {feedback.isLoading ? (
        <SkeletonLines lines={3} label="Loading feedback" />
      ) : feedback.isError ? (
        <EmptyState
          title="Failed to load feedback"
          description={feedback.error instanceof Error ? feedback.error.message : 'Unknown error'}
        />
      ) : feedback.items.length === 0 ? (
        <EmptyState title="No feedback" description="No answer was rated through the feedback tool yet." />
      ) : (
        <>
          <div className={tableStyles.frame}>
          <table className={tableStyles.table}>
            <thead>
              <tr className={tableStyles.headRow}>
                <th scope="col" className={tableStyles.headCell}>Question</th>
                <th scope="col" className={tableStyles.headCell}>Verdict</th>
                <th scope="col" className={tableStyles.headCell}>Reason</th>
                <th scope="col" className={tableStyles.headCell}>Project</th>
                <th scope="col" className={tableStyles.headCell}>Rated by</th>
                <th scope="col" className={tableStyles.headCell}>Asked</th>
                <th scope="col" className={tableStyles.headCell}>Actions</th>
              </tr>
            </thead>
            <tbody>
              {feedback.items.map(x => (
                <tr key={x.signalId} className={tableStyles.row}>
                  <td className={`${tableStyles.cell} max-w-[320px] truncate`} title={showHiddenCharacters(x.question)}>
                    {x.question === '' ? <span className="text-text-muted">Not retained</span> : showHiddenCharacters(x.question)}
                  </td>
                  <td className={tableStyles.cell}>
                    <div className="flex items-center gap-1.5">
                      <VerdictPill item={x} />
                      {x.correctedSql != null && <Pill tone="info">Corrected SQL</Pill>}
                    </div>
                  </td>
                  <td className={tableStyles.cell}>{x.reason == null ? '' : (FEEDBACK_REASON_LABEL[x.reason] ?? 'Other')}</td>
                  <td className={tableStyles.cell}>{x.projectName ?? (x.projectId == null ? '' : `Project ${x.projectId}`)}</td>
                  <td className={tableStyles.cell}>{x.ratedByName ?? NOT_RECORDED}</td>
                  <td className={`${tableStyles.cell} whitespace-nowrap`}>{formatDateTime(x.createdTime)}</td>
                  <td className={tableStyles.cell}>
                    <Button size="sm" type="button" aria-label={`View feedback on signal ${x.signalId}`} onClick={() => setViewing(x)}>
                      View
                    </Button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
          </div>
          <Pager {...feedback.tableProps.paging} />
        </>
      )}

      {viewing && (
        <Dialog
          open
          onClose={() => setViewing(null)}
          size="lg"
          title={`Rated ${viewing.verdict === VERDICT_CORRECT ? 'correct' : 'incorrect'}`}
          sub={`Signal ${viewing.signalId}`}
          footer={
            <>
            {viewing.projectId != null && (viewing.note != null || viewing.correctedSql != null) && (
              <Button
                size="sm"
                type="button"
                variant="primary"
                onClick={() => {
                  setGlossaryFrom(viewing);
                  setViewing(null);
                }}
              >
                Create glossary term from this
              </Button>
            )}
            <Button size="sm" type="button" onClick={() => setViewing(null)}>
              Close
            </Button>
            </>
          }
        >
          <div className="flex flex-col gap-4">
            <div className="grid grid-cols-2 gap-3 sm:grid-cols-3">
              <Fact label="Tool">{viewing.tool}</Fact>
              <Fact label="Asked by">{viewing.askedByName ?? NOT_RECORDED}</Fact>
              <Fact label="Rated by">
                {viewing.ratedByName ?? NOT_RECORDED}
                {viewing.fromCurator ? ' (curator)' : ''}
              </Fact>
              <Fact label="Asked">{formatDateTime(viewing.createdTime)}</Fact>
              <Fact label="Reason">{viewing.reason == null ? 'None given' : (FEEDBACK_REASON_LABEL[viewing.reason] ?? 'Other')}</Fact>
              <Fact label="Golden case">{viewing.promoted ? 'Promoted' : 'Not promoted'}</Fact>
            </div>
            <ContentBlock label="Question" text={viewing.question === '' ? null : viewing.question} />
            <ContentBlock label="SQL the answer ran" text={viewing.answerSql} mono />
            <ContentBlock label="Corrected SQL from the rater" text={viewing.correctedSql} mono />
            <ContentBlock label="Note" text={viewing.note} />
            {!viewing.fromCurator && (
              <p className="m-0 text-xs text-text-muted">
                This verdict was not recorded by a curator in a signed-in session, so learning does not count it as a
                confirmation.
              </p>
            )}
          </div>
        </Dialog>
      )}

      {glossaryFrom?.projectId != null && (
        <GlossaryTermDialog
          open
          onClose={() => setGlossaryFrom(null)}
          projectId={glossaryFrom.projectId}
          initialDefinition={glossaryDefinitionFrom(glossaryFrom)}
        />
      )}
    </>
  );
}
