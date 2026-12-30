import { useEffect, useState, type FormEvent } from 'react';
import { toast } from 'sonner';
import { AlertTriangle, Inbox, Pencil, Trash2 } from 'lucide-react';
import { Banner, Button, CardBody, Pill, Seg } from '@/components/beacon';
import { DataTable, type Column } from '@/components/data/DataTable';
import { EmptyState } from '@/components/data/EmptyState';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { Dialog } from '@/components/ui/Dialog';
import { describeError } from '@/lib/api';
import { KnowledgeSuggestionKind } from '@/lib/enums';
import { formatDateTime, formatNumber, formatRelativeTime } from '@/lib/format';
import { AnswerText, QuestionAnswerFields } from './QuestionAnswers';
import {
  checkQuestionAnswer,
  EMPTY_QUESTION_ANSWER,
  type QuestionAnswerErrors,
  type QuestionAnswerValues,
} from './questionAnswerForm';
import {
  useAcceptKnowledgeSuggestion,
  useDismissKnowledgeSuggestion,
  useKnowledgeSuggestions,
  useUpdateKnowledgeSuggestion,
  type KnowledgeSuggestionEntry,
  type KnowledgeSuggestionFilter,
} from './queries';

const KIND_OPTIONS: { value: KnowledgeSuggestionFilter; label: string }[] = [
  { value: '', label: 'All' },
  { value: 'gaps', label: 'Gaps' },
  { value: 'pairs', label: 'Suggested answers' },
];

/**
 * The gaps and suggested answers waiting for a review, shown to the project's curators only. The text is what people and
 * applications sent, so it is shown as plain text: its Markdown is not rendered and its link is not a link.
 */
export function KnowledgeSuggestions({ projectId }: { projectId: number }) {
  const suggestions = useKnowledgeSuggestions(projectId);
  const dismiss = useDismissKnowledgeSuggestion(projectId);
  const [reviewing, setReviewing] = useState<KnowledgeSuggestionEntry | null>(null);
  const [dismissing, setDismissing] = useState<KnowledgeSuggestionEntry | null>(null);
  const kind = suggestions.filters.kind as KnowledgeSuggestionFilter;

  const onConfirmDismiss = async () => {
    if (dismissing == null) {
      return;
    }
    try {
      await dismiss.mutateAsync(dismissing.id);
      setDismissing(null);
    } catch (err) {
      toast.error(describeError(err, 'Dismissing the suggestion failed'));
    }
  };

  const columns: Column<KnowledgeSuggestionEntry>[] = [
    {
      key: 'question',
      header: 'Question',
      sortKey: 'question',
      render: (r) => (
        <div className="flex min-w-0 flex-col items-start gap-1">
          <span className="font-medium text-text">{r.question}</span>
          {r.kind === KnowledgeSuggestionKind.Gap ? (
            <Pill title="A question the project's knowledge did not answer">Gap</Pill>
          ) : (
            <Pill tone="info" title="Someone suggested this answer">
              Suggested answer
            </Pill>
          )}
        </div>
      ),
    },
    {
      key: 'answer',
      header: 'Answer',
      render: (r) =>
        r.answer == null ? (
          <span className="text-text-muted">None yet</span>
        ) : (
          <div className="min-w-0">
            <AnswerText question={r.question} answer={r.answer} />
            {r.link != null && <div className="mt-1 break-all text-xs text-text-muted">{r.link}</div>}
          </div>
        ),
    },
    {
      key: 'reports',
      header: 'Reports',
      sortKey: 'reportCount',
      render: (r) => formatNumber(r.reportCount),
    },
    {
      key: 'lastReported',
      header: 'Last reported',
      sortKey: 'lastReportedTime',
      render: (r) => (
        <span className="text-text-muted" title={formatDateTime(r.lastReportedTime)}>
          {formatRelativeTime(r.lastReportedTime)}
        </span>
      ),
    },
    {
      key: 'actions',
      header: '',
      render: (r) => (
        <div className="flex justify-end gap-1">
          <Button
            variant="ghost"
            size="sm"
            icon={<Pencil />}
            title="Review"
            aria-label={`Review ${r.question}`}
            onClick={() => setReviewing(r)}
          />
          <Button
            variant="ghost"
            size="sm"
            icon={<Trash2 />}
            title="Dismiss"
            aria-label={`Dismiss ${r.question}`}
            onClick={() => setDismissing(r)}
          />
        </div>
      ),
    },
  ];

  return (
    <>
      <CardBody className="flex flex-col gap-3">
        <div className="flex flex-wrap items-start justify-between gap-3">
          <div>
            <h3 className="m-0 text-sm font-semibold text-text">Waiting for review</h3>
            <p className="m-0 mt-1 text-xs text-text-muted">
              Questions this project's knowledge did not answer, and answers people suggested. Agents get none of it until
              you accept it. The most reported come first.
            </p>
          </div>
          <Seg
            ariaLabel="What to show"
            value={kind}
            onChange={(value) => suggestions.setFilter('kind', value)}
            options={KIND_OPTIONS}
          />
        </div>
      </CardBody>

      {suggestions.isError ? (
        <CardBody>
          <EmptyState
            icon={<AlertTriangle />}
            title="The suggestions could not be loaded"
            description={describeError(suggestions.error, 'Reload the page to try again.')}
          />
        </CardBody>
      ) : (
        <CardBody flush>
          <DataTable
            columns={columns}
            rows={suggestions.items}
            {...suggestions.tableProps}
            rowKey={(r) => r.id}
            gridTemplate="1.4fr 1.6fr 0.4fr 0.6fr 90px"
            ariaLabel="Waiting for review"
            empty={
              <EmptyState
                icon={<Inbox />}
                title="Nothing is waiting for a review"
                description="Reported gaps and suggested answers appear here."
              />
            }
          />
        </CardBody>
      )}

      <ReviewDialog projectId={projectId} suggestion={reviewing} onClose={() => setReviewing(null)} />
      <ConfirmDialog
        open={dismissing != null}
        title="Dismiss suggestion"
        message={
          dismissing ? (
            <>
              Dismiss <strong>{dismissing.question}</strong>? It is deleted, and starts again at one report if it is
              reported later.
            </>
          ) : (
            ''
          )
        }
        confirmLabel="Dismiss"
        destructive
        busy={dismiss.isPending}
        onConfirm={() => void onConfirmDismiss()}
        onCancel={() => setDismissing(null)}
      />
    </>
  );
}

function ReviewDialog({
  projectId,
  suggestion,
  onClose,
}: {
  projectId: number;
  /** The gap or suggested answer to review; null keeps the dialog closed. */
  suggestion: KnowledgeSuggestionEntry | null;
  onClose: () => void;
}) {
  const [values, setValues] = useState<QuestionAnswerValues>(EMPTY_QUESTION_ANSWER);
  const [errors, setErrors] = useState<QuestionAnswerErrors>({});
  const [saveError, setSaveError] = useState<string | null>(null);
  const accept = useAcceptKnowledgeSuggestion(projectId);
  const update = useUpdateKnowledgeSuggestion(projectId);
  const saving = accept.isPending || update.isPending;
  const isGap = suggestion?.kind === KnowledgeSuggestionKind.Gap;

  useEffect(() => {
    if (suggestion == null) {
      return;
    }
    setValues({ question: suggestion.question, answer: suggestion.answer ?? '', link: suggestion.link ?? '' });
    setErrors({});
    setSaveError(null);
  }, [suggestion]);

  const save = async (accepting: boolean) => {
    if (suggestion == null) {
      return;
    }
    const { errors: found, input } = checkQuestionAnswer(values, accepting || !isGap);
    setErrors(found);
    if (input == null) {
      return;
    }
    setSaveError(null);
    try {
      if (accepting) {
        await accept.mutateAsync({ suggestionId: suggestion.id, ...input });
      } else {
        await update.mutateAsync({ suggestionId: suggestion.id, ...input });
      }
      onClose();
    } catch (err) {
      setSaveError(describeError(err, 'Saving the suggestion failed'));
    }
  };

  const onSubmit = (event: FormEvent) => {
    event.preventDefault();
    void save(true);
  };

  return (
    <Dialog
      open={suggestion != null}
      onClose={onClose}
      size="md"
      title={isGap ? 'Review gap' : 'Review suggested answer'}
      sub="Check the text before you accept it: agents of this project read it as written. Remove secrets and personal data."
      footer={
        <>
          <Button type="button" onClick={onClose} disabled={saving}>
            Cancel
          </Button>
          <Button type="button" onClick={() => void save(false)} disabled={saving}>
            Save for later
          </Button>
          <Button type="submit" form="knowledge-suggestion-form" variant="primary" disabled={saving}>
            {saving ? 'Saving…' : 'Accept'}
          </Button>
        </>
      }
    >
      <form id="knowledge-suggestion-form" onSubmit={onSubmit} noValidate className="flex flex-col gap-4">
        <QuestionAnswerFields idPrefix="suggestion" values={values} errors={errors} onChange={setValues} />
      </form>

      {saveError != null && (
        <Banner className="mt-4" tone="crit" icon={<AlertTriangle />} title="The suggestion was not saved" sub={saveError} />
      )}
    </Dialog>
  );
}
