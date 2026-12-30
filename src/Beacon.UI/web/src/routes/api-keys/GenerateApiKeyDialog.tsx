import { useEffect, useState } from 'react';
import { useForm } from 'react-hook-form';
import { zodResolver } from '@hookform/resolvers/zod';
import { z } from 'zod';
import { toast } from 'sonner';
import { AlertTriangle } from 'lucide-react';
import { Dialog } from '@/components/ui/Dialog';
import { Button, Banner, Field, Input, Select } from '@/components/beacon';
import { SearchMultiSelect } from '@/components/data/SearchMultiSelect';
import { usePermissions } from '@/auth/useAuth';
import { DocumentAudience } from '@/lib/enums';
import { useCreateApiKey } from './queries';

/**
 * A project the key may use: the picker lists only projects the signed-in user reads without the Admin bypass (open
 * projects, and restricted ones they are a member of), because keys never carry that bypass.
 */
interface KeyProject {
  id: number;
  name: string;
}

const SCOPES = ['Read', 'Execute'] as const;
type Scope = (typeof SCOPES)[number];

/** Server default for a key created without an expiry date (`Beacon:ApiKeys`). */
const DEFAULT_LIFETIME_DAYS = 90;

const AUDIENCE_OPTIONS: { value: DocumentAudience; label: string }[] = [
  { value: DocumentAudience.Project, label: 'Everything the projects allow' },
  { value: DocumentAudience.SignedIn, label: 'Documents for signed-in users only' },
  { value: DocumentAudience.Public, label: 'Public documents only' },
];

const SCHEMA = z.object({
  name: z.string().trim().min(1, 'Name is required').max(100),
  scopeRead: z.boolean().optional(),
  scopeExecute: z.boolean().optional(),
  expiresAt: z.string().optional(),
}).refine(
  v => Boolean(v.scopeRead || v.scopeExecute),
  { message: 'Pick at least one scope', path: ['scopeRead'] },
);

/** Tomorrow as a `yyyy-mm-dd` date-input value: the earliest expiry the server accepts. */
function tomorrow(): string {
  const date = new Date();
  date.setDate(date.getDate() + 1);
  return date.toISOString().slice(0, 10);
}

type FormValues = z.infer<typeof SCHEMA>;

interface GenerateApiKeyDialogProps {
  open: boolean;
  onClose: () => void;
}

export function GenerateApiKeyDialog({ open, onClose }: GenerateApiKeyDialogProps) {
  const create = useCreateApiKey();
  // Execute keys need write permission (Editor or above); a Viewer issues Read keys only. Execute stays disabled
  // until the permissions have loaded, and if they cannot be loaded (the server decides either way).
  const permissions = usePermissions(open);
  const canIssueExecute = permissions.data?.canWrite === true;
  const executeHint = permissions.data
    ? (canIssueExecute ? null : ' (requires the Editor role)')
    : (permissions.isError ? ' (could not check your permissions)' : ' (checking your permissions…)');

  // The plaintext key lives in component state ONLY for the lifetime of this
  // dialog (CLAUDE.md §1.3 — never persist or log it).
  const [plainKey, setPlainKey] = useState<string | null>(null);
  const [copied, setCopied] = useState(false);
  // Every key names its projects; the server refuses a key without one and never lets it exceed its owner.
  const [projects, setProjects] = useState<KeyProject[]>([]);
  const [projectsError, setProjectsError] = useState(false);
  const [audience, setAudience] = useState<DocumentAudience>(DocumentAudience.Project);

  const {
    register,
    handleSubmit,
    reset,
    setError,
    watch,
    formState: { errors, isSubmitting },
  } = useForm<FormValues>({
    resolver: zodResolver(SCHEMA),
    defaultValues: { name: '', scopeRead: true, scopeExecute: false, expiresAt: '' },
  });

  // A box checked before the permissions said no stays enabled, so it can be unchecked.
  const executeChecked = watch('scopeExecute') === true;

  useEffect(() => {
    if (open) {
      setPlainKey(null);
      setCopied(false);
      setProjects([]);
      setProjectsError(false);
      setAudience(DocumentAudience.Project);
      reset({ name: '', scopeRead: true, scopeExecute: false, expiresAt: '' });
    }
  }, [open, reset]);

  const handleClose = () => {
    setPlainKey(null);
    setCopied(false);
    // Drop the mutation result too — otherwise the raw key lingers in
    // react-query's mutation state after the dialog closes (§1.3).
    create.reset();
    onClose();
  };

  const onSubmit = handleSubmit(async values => {
    // Never turn a requested Execute key into a Read key silently: say why it cannot be issued instead.
    if (values.scopeExecute && !canIssueExecute) {
      setError('scopeExecute', {
        message: 'Execute keys need the Editor role. Uncheck Execute to create a Read key.',
      });
      return;
    }

    const scopes: Scope[] = [];
    if (values.scopeRead) scopes.push('Read');
    if (values.scopeExecute) scopes.push('Execute');
    if (scopes.length === 0) {
      setError('scopeRead', { message: 'Pick at least one scope' });
      return;
    }

    if (projects.length === 0) {
      setProjectsError(true);
      return;
    }

    const expiresAt = values.expiresAt?.trim() ? new Date(values.expiresAt) : null;
    if (expiresAt && Number.isNaN(expiresAt.getTime())) {
      toast.error('Invalid expiration date');
      return;
    }

    try {
      const result = await create.mutateAsync({
        name: values.name,
        scopes,
        allowedProjectIds: projects.map(x => x.id),
        maxDocumentAudience: audience,
        expiresAt,
      });
      setPlainKey(result.plainTextKey);
      toast.success('API key generated');
    } catch {
      // createSimpleMutation already surfaced the error toast — keep the
      // dialog open so the user can retry.
    }
  });

  const copyKey = async () => {
    if (plainKey == null) return;
    try {
      await navigator.clipboard.writeText(plainKey);
      setCopied(true);
    } catch {
      toast.error('Could not copy automatically — select and copy manually.');
    }
  };

  return (
    <Dialog
      open={open}
      onClose={handleClose}
      title={plainKey ? 'API key generated' : 'Generate API key'}
      sub={plainKey
        ? 'Copy this key now. It will not be shown again.'
        : 'Scoped key for CI pipelines, monitoring bots, and MCP clients.'}
      size="md"
      closeOnBackdrop={!plainKey}
      closeOnEscape={!plainKey}
      footer={
        plainKey ? (
          <Button type="button" variant="primary" onClick={handleClose}>
            Done — I've copied the key
          </Button>
        ) : (
          <>
            <Button type="button" onClick={handleClose} disabled={isSubmitting}>
              Cancel
            </Button>
            <Button type="submit" form="apikey-form" variant="primary" disabled={isSubmitting}>
              {isSubmitting ? 'Generating…' : 'Generate key'}
            </Button>
          </>
        )
      }
    >
      {plainKey ? (
        <div className="grid gap-3">
          <Banner
            tone="crit"
            icon={<AlertTriangle />}
            title="This key will not be shown again."
            sub="Copy it now and store it securely."
          />
          <div className="flex items-center gap-2 p-3 border border-border rounded-md bg-surface-2">
            <div className="font-mono text-sm break-all flex-1">{plainKey}</div>
            <Button type="button" variant="primary" onClick={copyKey}>
              {copied ? 'Copied' : 'Copy'}
            </Button>
          </div>
        </div>
      ) : (
        <form id="apikey-form" onSubmit={onSubmit} noValidate className="flex flex-col gap-3.5">
          <Field label={<>Key name <span className="text-crit">*</span></>}>
            <Input
              id="apikey-name"
              type="text"
              placeholder="e.g. CI Pipeline"
              aria-invalid={!!errors.name}
              {...register('name')}
            />
            {errors.name && <span className="text-xs text-crit">{errors.name.message}</span>}
          </Field>

          <Field label={<>Scopes <span className="text-crit">*</span></>}>
            <div className="flex flex-col">
              <label className="flex items-center gap-2 py-1.5">
                <input type="checkbox" {...register('scopeRead')} />
                <span><strong>Read</strong> — read-only access: lists, configs, reports and stored results</span>
              </label>
              <label className="flex items-center gap-2 py-1.5">
                <input type="checkbox" disabled={!canIssueExecute && !executeChecked} {...register('scopeExecute')} />
                <span>
                  <strong>Execute</strong> — run queries and MCP tools, change data, trigger scans and jobs
                  {executeHint && <span className="text-text-muted">{executeHint}</span>}
                </span>
              </label>
            </div>
            {errors.scopeRead && <span className="text-xs text-crit">{errors.scopeRead.message}</span>}
            {errors.scopeExecute && <span className="text-xs text-crit">{errors.scopeExecute.message}</span>}
          </Field>

          {/* Not a <Field>: that wraps its children in a <label>, and the picker holds its own checkboxes. */}
          <div className="flex flex-col gap-1.5">
            <span className="text-xs font-medium text-text-muted">
              Projects <span className="text-crit">*</span>
            </span>
            <SearchMultiSelect<KeyProject>
              path="/beacon/api/projects"
              params={{ forApiKey: true }}
              queryKey={['projects']}
              selected={projects}
              onChange={x => {
                setProjects(x);
                setProjectsError(false);
              }}
              getId={x => x.id}
              getLabel={x => x.name}
              noun="projects"
              hasError={projectsError}
            />
            {projectsError
              ? <span className="text-xs text-crit">Pick at least one project</span>
              : <span className="text-xs text-text-subtle">The key works only in these projects, and only while you can use them.</span>}
          </div>

          <Field
            label="Serves"
            hint={audience === DocumentAudience.Project
              ? 'Cannot be changed later.'
              : 'The key reads these imported documents and nothing else: no data, no queries, no generated documentation. Cannot be changed later.'}
          >
            <Select
              id="apikey-audience"
              value={audience}
              onChange={x => setAudience(Number(x.target.value) as DocumentAudience)}
            >
              {AUDIENCE_OPTIONS.map(x => <option key={x.value} value={x.value}>{x.label}</option>)}
            </Select>
          </Field>

          <Field
            label="Expiration date"
            hint={`Leave empty for ${DEFAULT_LIFETIME_DAYS} days. Every key expires; the server caps the lifetime (365 days unless configured otherwise).`}
          >
            <Input
              id="apikey-expires"
              type="date"
              min={tomorrow()}
              {...register('expiresAt')}
            />
          </Field>
        </form>
      )}
    </Dialog>
  );
}
