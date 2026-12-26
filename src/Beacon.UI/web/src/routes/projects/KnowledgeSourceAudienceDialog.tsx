import { useEffect, useState, type FormEvent } from 'react';
import { AlertTriangle } from 'lucide-react';
import { Banner, Button, Field, Select } from '@/components/beacon';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { Dialog } from '@/components/ui/Dialog';
import { describeError, httpErrorInfo } from '@/lib/api';
import { DocumentAudience, KnowledgeSourceType } from '@/lib/enums';
import { formatNumber } from '@/lib/format';
import { useSetKnowledgeSourceAudience, type KnowledgeSourceEntry } from './queries';

const AUDIENCES: { value: DocumentAudience; label: string; hint: string }[] = [
  {
    value: DocumentAudience.Project,
    label: 'Project',
    hint: 'Only people and agents who can read this project.',
  },
  {
    value: DocumentAudience.SignedIn,
    label: 'Signed-in users',
    hint: 'Also everyone who uses something connected with a key or caller for signed-in users, such as an assistant in your product. They need no access to this project.',
  },
  {
    value: DocumentAudience.Public,
    label: 'Public',
    hint: 'Also everyone who uses something connected with a key or caller for public documents, such as an assistant on your website. They need no access to this project and no account.',
  },
];

/** The audiences that give more readers than each one: those a source is opened to by leaving it. Never told by the enum's numbers. */
const OPENS_TO: Record<DocumentAudience, readonly DocumentAudience[]> = {
  [DocumentAudience.Project]: [DocumentAudience.SignedIn, DocumentAudience.Public],
  [DocumentAudience.SignedIn]: [DocumentAudience.Public],
  [DocumentAudience.Public]: [],
};

/** The short name of an audience, for the list. */
export function audienceLabel(audience: DocumentAudience): string {
  return audience === DocumentAudience.SignedIn
    ? 'Signed in'
    : (AUDIENCES.find((x) => x.value === audience)?.label ?? 'Unknown');
}

/** What a kind of source brings in that its curator may not think of when it is opened to more readers. */
function typeWarning(source: KnowledgeSourceEntry): string {
  switch (source.type) {
    case KnowledgeSourceType.Push:
      return 'Whatever its API keys push later is open to them at once, without a review in Beacon.';
    case KnowledgeSourceType.QuestionAnswers:
      return 'Every question and answer a project admin adds later is open to them at once.';
    case KnowledgeSourceType.Upload:
      return 'Every file uploaded to it later is open to them at once.';
    case KnowledgeSourceType.Website:
      return 'Its pages are public already, but pages the website adds later are open to them after the next sync, without a review in Beacon.';
    default:
      return 'This publishes every page in the scope of the source that its Confluence account can read and that has no page restriction, including pages in spaces only some groups may read. Pages added there later are published after the next sync. Check that all of them may be read outside the project.';
  }
}

interface KnowledgeSourceAudienceDialogProps {
  projectId: number;
  /** The source to change; null closes the dialog. */
  source: KnowledgeSourceEntry | null;
  onClose: () => void;
  /** Someone else changed the source: reads it again. */
  onStale: () => Promise<unknown>;
}

/**
 * Changes whom a source's documents are for. Opening them to more readers takes a second step that says who will be able to
 * read them; closing them again is saved at once.
 */
export function KnowledgeSourceAudienceDialog({ projectId, source, onClose, onStale }: KnowledgeSourceAudienceDialogProps) {
  const [audience, setAudience] = useState<DocumentAudience>(DocumentAudience.Project);
  const [confirming, setConfirming] = useState(false);
  const [saveError, setSaveError] = useState<string | null>(null);
  const change = useSetKnowledgeSourceAudience(projectId);

  const sourceId = source?.id;
  const current = source?.audience;

  useEffect(() => {
    setSaveError(null);
  }, [sourceId]);

  // Starts over when the source's audience changes under the open dialog: a choice made against the old one may open the
  // source without the confirmation.
  useEffect(() => {
    if (current != null) {
      setAudience(current);
      setConfirming(false);
    }
  }, [sourceId, current]);

  if (source == null) {
    return null;
  }

  // An audience this version does not know: ask, too.
  const wider = OPENS_TO[source.audience] as readonly DocumentAudience[] | undefined;
  const opens = wider?.includes(audience) ?? true;

  const save = async () => {
    setSaveError(null);
    try {
      await change.mutateAsync({ id: source.id, audience, expectedAudience: source.audience });
      onClose();
    } catch (err) {
      setConfirming(false);
      if (httpErrorInfo(err)?.status === 409) {
        await onStale();
      }
      setSaveError(describeError(err, 'Changing the audience failed'));
    }
  };

  const onSubmit = (event: FormEvent) => {
    event.preventDefault();
    if (opens) {
      setConfirming(true);
    } else {
      void save();
    }
  };

  if (confirming) {
    const isPublic = audience === DocumentAudience.Public;
    return (
      <ConfirmDialog
        open
        title={isPublic ? 'Make these documents public?' : 'Open these documents to signed-in users?'}
        message={
          <div className="flex flex-col gap-3">
            <p className="m-0">
              {isPublic ? (
                <>
                  <strong>Anyone</strong> will be able to read every document of <strong>{source.name}</strong> (
                  {formatNumber(source.documentCount)} now, and all added later) through whatever is connected to this
                  project with a key or caller for public documents, such as an assistant on your website. That includes people
                  without an account and people who may not read this project.
                </>
              ) : (
                <>
                  <strong>Every signed-in user</strong> of whatever is connected to this project with a key or caller for
                  signed-in users will be able to read every document of <strong>{source.name}</strong> (
                  {formatNumber(source.documentCount)} now, and all added later). That includes people who may not read this
                  project.
                </>
              )}
            </p>
            <p className="m-0">{typeWarning(source)}</p>
            <p className="m-0">You can change it back, but not what someone has already read.</p>
          </div>
        }
        confirmLabel={isPublic ? 'Make public' : 'Open to signed-in users'}
        destructive
        busy={change.isPending}
        onConfirm={() => void save()}
        onCancel={() => setConfirming(false)}
      />
    );
  }

  return (
    <Dialog
      open
      onClose={onClose}
      size="md"
      title="Change audience"
      sub={`Who may read the documents of ${source.name}.`}
      footer={
        <>
          <Button type="button" onClick={onClose} disabled={change.isPending}>
            Cancel
          </Button>
          <Button
            type="submit"
            form="knowledge-source-audience-form"
            variant="primary"
            disabled={change.isPending || audience === source.audience}
          >
            {change.isPending ? 'Saving…' : opens ? 'Continue' : 'Save'}
          </Button>
        </>
      }
    >
      <form id="knowledge-source-audience-form" onSubmit={onSubmit} className="flex flex-col gap-3">
        {saveError && (
          <Banner tone="crit" icon={<AlertTriangle />} title="The audience was not changed" sub={saveError} />
        )}
        <Field label="Audience" hint={AUDIENCES.find((x) => x.value === audience)?.hint}>
          <Select
            id="knowledge-source-audience"
            value={audience}
            onChange={(x) => setAudience(Number(x.target.value) as DocumentAudience)}
          >
            {AUDIENCES.map((x) => (
              <option key={x.value} value={x.value}>
                {x.label}
              </option>
            ))}
          </Select>
        </Field>
        <p className="m-0 text-xs text-text-muted">
          Applies to every document of the source, from the next search or read on.
        </p>
      </form>
    </Dialog>
  );
}
