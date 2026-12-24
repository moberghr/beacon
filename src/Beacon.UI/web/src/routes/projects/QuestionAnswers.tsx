import { useEffect, useLayoutEffect, useRef, useState, type FormEvent } from 'react';
import { toast } from 'sonner';
import { AlertTriangle, ExternalLink, MessageCircleQuestion, Pencil, Plus, Trash2 } from 'lucide-react';
import { Banner, Button, CardBody, Field, Input, Textarea } from '@/components/beacon';
import { DataTable, type Column } from '@/components/data/DataTable';
import { EmptyState } from '@/components/data/EmptyState';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { Dialog } from '@/components/ui/Dialog';
import { describeError } from '@/lib/api';
import { formatDateTime, formatRelativeTime } from '@/lib/format';
import { useSearchFilter } from '@/lib/usePagedList';
import {
  useCreateQuestionAnswer,
  useDeleteQuestionAnswer,
  useQuestionAnswers,
  useUpdateQuestionAnswer,
  type QuestionAnswerEntry,
} from './queries';

/** At most this many characters in a question, as the server stores it. */
const MAX_QUESTION_LENGTH = 500;

/** Who may change the pairs, said to everyone else. */
export const QUESTION_ANSWER_CURATORS_NOTE = 'Only a project admin of this project (or an Admin) changes questions and answers.';

/** An answer cut at three lines, with a control to read the rest when (and only when) something is cut off. */
function AnswerText({ question, answer }: { question: string; answer: string }) {
  const ref = useRef<HTMLDivElement>(null);
  const [expanded, setExpanded] = useState(false);
  const [cut, setCut] = useState(false);

  useLayoutEffect(() => {
    const element = ref.current;
    if (element == null || expanded) {
      return undefined;
    }
    const measure = () => setCut(element.scrollHeight > element.clientHeight);
    measure();
    if (typeof ResizeObserver === 'undefined') {
      return undefined;
    }
    const observer = new ResizeObserver(measure);
    observer.observe(element);
    return () => observer.disconnect();
  }, [answer, expanded]);

  const label = expanded ? 'Show less' : 'Show full answer';

  return (
    <>
      <div ref={ref} className={expanded ? 'whitespace-pre-line' : 'line-clamp-3 whitespace-pre-line'}>
        {answer}
      </div>
      {cut && (
        <Button
          variant="ghost"
          size="sm"
          className="mt-1"
          aria-expanded={expanded}
          aria-label={`${label}: ${question}`}
          onClick={() => setExpanded(!expanded)}
        >
          {label}
        </Button>
      )}
    </>
  );
}

/**
 * A project's question-and-answer pairs. Everyone who reads the project sees them; `canCurate` (its project admin, or an
 * Admin) adds, edits and deletes them.
 */
export function QuestionAnswers({ projectId, canCurate }: { projectId: number; canCurate: boolean }) {
  const pairs = useQuestionAnswers(projectId);
  const remove = useDeleteQuestionAnswer(projectId);
  const [search, setSearch] = useSearchFilter(pairs.filters.search, (value) => pairs.setFilter('search', value));
  const [adding, setAdding] = useState(false);
  const [editing, setEditing] = useState<QuestionAnswerEntry | null>(null);
  const [deleting, setDeleting] = useState<QuestionAnswerEntry | null>(null);

  const onConfirmDelete = async () => {
    if (deleting == null) {
      return;
    }
    try {
      await remove.mutateAsync(deleting.id);
      setDeleting(null);
    } catch (err) {
      toast.error(describeError(err, 'Deleting the question failed'));
    }
  };

  const columns: Column<QuestionAnswerEntry>[] = [
    {
      key: 'question',
      header: 'Question',
      sortKey: 'question',
      render: (r) => <span className="font-medium text-text">{r.question}</span>,
    },
    {
      key: 'answer',
      header: 'Answer',
      render: (r) => (
        <div className="min-w-0">
          <AnswerText question={r.question} answer={r.answer} />
          {r.link != null && (
            <a
              href={r.link}
              target="_blank"
              rel="noopener noreferrer"
              className="mt-1 inline-flex items-center gap-1 text-xs"
              aria-label={`Link of ${r.question}`}
            >
              <ExternalLink size={12} /> Link
            </a>
          )}
        </div>
      ),
    },
    {
      key: 'updated',
      header: 'Changed',
      sortKey: 'updatedTime',
      render: (r) => (
        <span className="text-text-muted" title={formatDateTime(r.updatedTime)}>
          {formatRelativeTime(r.updatedTime)}
        </span>
      ),
    },
    ...(canCurate
      ? [
          {
            key: 'actions',
            header: '',
            render: (r: QuestionAnswerEntry) => (
              <div className="flex justify-end gap-1">
                <Button
                  variant="ghost"
                  size="sm"
                  icon={<Pencil />}
                  title="Edit"
                  aria-label={`Edit ${r.question}`}
                  onClick={() => setEditing(r)}
                />
                <Button
                  variant="ghost"
                  size="sm"
                  icon={<Trash2 />}
                  title="Delete"
                  aria-label={`Delete ${r.question}`}
                  onClick={() => setDeleting(r)}
                />
              </div>
            ),
          },
        ]
      : []),
  ];

  const searching = pairs.filters.search !== '';

  return (
    <>
      <CardBody className="flex flex-col gap-3">
        <div className="flex flex-wrap items-start justify-between gap-3">
          <div>
            <h3 className="m-0 text-sm font-semibold text-text">Questions and answers</h3>
            <p className="m-0 mt-1 text-xs text-text-muted">
              Short answers written for this project. Agents find them with search, like its other documents.
            </p>
          </div>
          <div className="flex flex-wrap gap-2">
            <Input
              type="search"
              aria-label="Search questions and answers"
              placeholder="Search"
              value={search}
              onChange={(e) => setSearch(e.target.value)}
            />
            {canCurate && (
              <Button size="sm" icon={<Plus />} onClick={() => setAdding(true)}>
                Add question
              </Button>
            )}
          </div>
        </div>
        {!canCurate && <p className="m-0 text-xs text-text-muted">{QUESTION_ANSWER_CURATORS_NOTE}</p>}
      </CardBody>

      {pairs.isError ? (
        <CardBody>
          <EmptyState
            icon={<AlertTriangle />}
            title="The questions and answers could not be loaded"
            description={describeError(pairs.error, 'Reload the page to try again.')}
          />
        </CardBody>
      ) : (
        <CardBody flush>
          <DataTable
            columns={columns}
            rows={pairs.items}
            {...pairs.tableProps}
            rowKey={(r) => r.id}
            gridTemplate={canCurate ? '1.2fr 2fr 0.6fr 90px' : '1.2fr 2fr 0.6fr'}
            ariaLabel="Questions and answers"
            empty={
              <EmptyState
                icon={<MessageCircleQuestion />}
                title={searching ? 'No question or answer matches' : 'No questions and answers yet'}
                description={
                  searching
                    ? 'Try other words, or clear the search.'
                    : 'Questions are not listed here while their knowledge source is disabled.'
                }
              />
            }
          />
        </CardBody>
      )}

      {canCurate && (
        <>
          <QuestionAnswerDialog
            open={adding || editing != null}
            projectId={projectId}
            pair={editing}
            onClose={() => {
              setAdding(false);
              setEditing(null);
            }}
          />
          <ConfirmDialog
            open={deleting != null}
            title="Delete question"
            message={
              deleting ? (
                <>
                  Delete <strong>{deleting.question}</strong>? Its text is wiped and agents no longer get it. This cannot be undone.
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
      )}
    </>
  );
}

interface FormValues {
  question: string;
  answer: string;
  link: string;
}

const EMPTY: FormValues = { question: '', answer: '', link: '' };

function QuestionAnswerDialog({
  open,
  projectId,
  pair,
  onClose,
}: {
  open: boolean;
  projectId: number;
  /** The pair to edit; null adds a new one. */
  pair: QuestionAnswerEntry | null;
  onClose: () => void;
}) {
  const [values, setValues] = useState<FormValues>(EMPTY);
  const [errors, setErrors] = useState<Partial<FormValues>>({});
  const [saveError, setSaveError] = useState<string | null>(null);
  const create = useCreateQuestionAnswer(projectId);
  const update = useUpdateQuestionAnswer(projectId);
  const saving = create.isPending || update.isPending;

  useEffect(() => {
    if (!open) {
      return;
    }
    setValues(pair ? { question: pair.question, answer: pair.answer, link: pair.link ?? '' } : EMPTY);
    setErrors({});
    setSaveError(null);
  }, [open, pair]);

  const set = (field: keyof FormValues, value: string) => setValues((previous) => ({ ...previous, [field]: value }));

  const onSubmit = async (event: FormEvent) => {
    event.preventDefault();
    const question = values.question.trim();
    const answer = values.answer.trim();
    const link = values.link.trim();
    const found: Partial<FormValues> = {
      ...(question === '' ? { question: 'Enter the question.' } : {}),
      ...(answer === '' ? { answer: 'Enter the answer.' } : {}),
      ...(link !== '' && !link.startsWith('https://') ? { link: 'Enter a full https address, or leave it empty.' } : {}),
    };
    setErrors(found);
    if (Object.keys(found).length > 0) {
      return;
    }
    setSaveError(null);
    const input = { question, answer, link: link === '' ? null : link };
    try {
      if (pair) {
        await update.mutateAsync({ documentId: pair.id, ...input });
      } else {
        await create.mutateAsync(input);
      }
      onClose();
    } catch (err) {
      setSaveError(describeError(err, 'Saving the question failed'));
    }
  };

  return (
    <Dialog
      open={open}
      onClose={onClose}
      size="md"
      title={pair ? 'Edit question' : 'Add a question'}
      sub="Agents of this project read the answer as written. Do not enter secrets or personal data."
      footer={
        <>
          <Button type="button" onClick={onClose} disabled={saving}>
            Cancel
          </Button>
          <Button type="submit" form="question-answer-form" variant="primary" disabled={saving}>
            {saving ? 'Saving…' : pair ? 'Save changes' : 'Add question'}
          </Button>
        </>
      }
    >
      <form id="question-answer-form" onSubmit={onSubmit} noValidate className="flex flex-col gap-4">
        <Field label="Question" htmlFor="qa-question" hint="As someone would ask it.">
          <Input
            id="qa-question"
            value={values.question}
            onChange={(e) => set('question', e.target.value)}
            aria-invalid={!!errors.question}
            maxLength={MAX_QUESTION_LENGTH}
          />
          {errors.question && <span className="text-xs text-crit">{errors.question}</span>}
        </Field>
        <Field label="Answer" htmlFor="qa-answer" hint="Markdown is allowed.">
          <Textarea
            id="qa-answer"
            rows={8}
            value={values.answer}
            onChange={(e) => set('answer', e.target.value)}
            aria-invalid={!!errors.answer}
          />
          {errors.answer && <span className="text-xs text-crit">{errors.answer}</span>}
        </Field>
        <Field label="Link (optional)" htmlFor="qa-link" hint="Where the answer comes from. Agents show it as the source.">
          <Input
            id="qa-link"
            type="url"
            value={values.link}
            onChange={(e) => set('link', e.target.value)}
            aria-invalid={!!errors.link}
          />
          {errors.link && <span className="text-xs text-crit">{errors.link}</span>}
        </Field>
      </form>

      {saveError != null && (
        <Banner className="mt-4" tone="crit" icon={<AlertTriangle />} title="The question was not saved" sub={saveError} />
      )}
    </Dialog>
  );
}
