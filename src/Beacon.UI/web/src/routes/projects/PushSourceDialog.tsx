import { useEffect, useState, type FormEvent } from 'react';
import { AlertTriangle } from 'lucide-react';
import { Banner, Button, Field, Input } from '@/components/beacon';
import { Dialog } from '@/components/ui/Dialog';
import { describeError } from '@/lib/api';
import { useCreatePushSource, useUpdatePushSource, type KnowledgeSourceEntry } from './queries';

/** At most this many characters in a name, as the server stores it. */
const MAX_NAME_LENGTH = 200;

/** At most this many API keys per source, as the server accepts them. */
const MAX_API_KEYS = 20;

interface FormValues {
  name: string;
  key: string;
  apiKeyIds: string;
}

type FormErrors = Partial<Record<keyof FormValues, string>>;

const EMPTY: FormValues = { name: '', key: '', apiKeyIds: '' };

/** The largest id the server accepts: ids are 32-bit integers there. */
const MAX_API_KEY_ID = 2147483647;

/** A positive whole number without a sign or leading zero, at most the largest id the server accepts. */
function isApiKeyId(value: string): boolean {
  return /^[1-9]\d{0,9}$/.test(value) && Number(value) <= MAX_API_KEY_ID;
}

function splitIds(value: string): string[] {
  return [...new Set(value.split(/[\s,]+/).filter((x) => x !== ''))];
}

function validate(values: FormValues, editing: boolean): FormErrors {
  const errors: FormErrors = {};
  const name = values.name.trim();
  if (name === '') {
    errors.name = 'Enter a name.';
  } else if (name.length > MAX_NAME_LENGTH) {
    errors.name = `The name may be at most ${MAX_NAME_LENGTH} characters long.`;
  }
  if (!editing && !/^[a-z0-9][a-z0-9._-]{0,99}$/.test(values.key.trim())) {
    errors.key = 'Use lower-case letters, digits, dots, hyphens and underscores, starting with a letter or digit.';
  }
  const ids = splitIds(values.apiKeyIds);
  if (ids.some((x) => !isApiKeyId(x))) {
    errors.apiKeyIds = 'Enter the ids of the API keys as numbers, separated by commas.';
  } else if (ids.length > MAX_API_KEYS) {
    errors.apiKeyIds = `A push source may name at most ${MAX_API_KEYS} API keys.`;
  }
  return errors;
}

interface PushSourceDialogProps {
  open: boolean;
  projectId: number;
  /** The push source to edit; null adds a new one. */
  source: KnowledgeSourceEntry | null;
  onClose: () => void;
}

/**
 * Adds or edits a push source: its name, its key in the push API (fixed once created) and the API keys that may write to
 * it. Keys are named by id, as the API keys pages show them.
 */
export function PushSourceDialog({ open, projectId, source, onClose }: PushSourceDialogProps) {
  const editing = source != null;
  const [values, setValues] = useState<FormValues>(EMPTY);
  const [errors, setErrors] = useState<FormErrors>({});
  const [saveError, setSaveError] = useState<string | null>(null);
  const create = useCreatePushSource(projectId);
  const update = useUpdatePushSource(projectId);
  const saving = create.isPending || update.isPending;

  useEffect(() => {
    if (!open) {
      return;
    }
    setValues(source ? { name: source.name, key: source.pushKey ?? '', apiKeyIds: source.apiKeyIds.join(', ') } : EMPTY);
    setErrors({});
    setSaveError(null);
  }, [open, source]);

  const set = (field: keyof FormValues, value: string) => setValues((previous) => ({ ...previous, [field]: value }));

  const onSubmit = async (event: FormEvent) => {
    event.preventDefault();
    const found = validate(values, editing);
    setErrors(found);
    if (Object.keys(found).length > 0) {
      return;
    }
    setSaveError(null);
    const name = values.name.trim();
    const apiKeyIds = splitIds(values.apiKeyIds).map(Number);
    try {
      if (source) {
        await update.mutateAsync({ id: source.id, name, apiKeyIds });
      } else {
        await create.mutateAsync({ name, key: values.key.trim(), apiKeyIds });
      }
      onClose();
    } catch (err) {
      setSaveError(describeError(err, editing ? 'Saving the push source failed' : 'Adding the push source failed'));
    }
  };

  return (
    <Dialog
      open={open}
      onClose={onClose}
      size="md"
      title={editing ? 'Edit push source' : 'Add a push source'}
      sub="Another system writes documents here through the API, and agents read them as documentation of this project."
      footer={
        <>
          <Button type="button" onClick={onClose} disabled={saving}>
            Cancel
          </Button>
          <Button type="submit" form="push-source-form" variant="primary" disabled={saving}>
            {saving ? 'Saving…' : editing ? 'Save changes' : 'Add source'}
          </Button>
        </>
      }
    >
      <form id="push-source-form" onSubmit={onSubmit} noValidate className="flex flex-col gap-4">
        <Field label="Name" htmlFor="ps-name" hint="How the source is listed in this project.">
          <Input
            id="ps-name"
            value={values.name}
            onChange={(e) => set('name', e.target.value)}
            aria-invalid={!!errors.name}
            maxLength={MAX_NAME_LENGTH}
          />
          {errors.name && <span className="text-xs text-crit">{errors.name}</span>}
        </Field>

        <Field
          label="Key"
          htmlFor="ps-key"
          hint={
            editing
              ? 'The key is part of the address documents are pushed to, so it cannot be changed.'
              : 'Part of the address documents are pushed to, for example crm-handbook. It cannot be changed later.'
          }
        >
          <Input
            id="ps-key"
            value={values.key}
            onChange={(e) => set('key', e.target.value)}
            disabled={editing}
            aria-invalid={!!errors.key}
            maxLength={100}
          />
          {errors.key && <span className="text-xs text-crit">{errors.key}</span>}
        </Field>

        <Field
          label="API key ids"
          htmlFor="ps-keys"
          hint="Only these keys may write here. The API keys page shows each key's id. A key needs the Execute scope and must be limited to this project alone. Separate several with commas."
        >
          <Input
            id="ps-keys"
            value={values.apiKeyIds}
            onChange={(e) => set('apiKeyIds', e.target.value)}
            aria-invalid={!!errors.apiKeyIds}
          />
          {errors.apiKeyIds && <span className="text-xs text-crit">{errors.apiKeyIds}</span>}
        </Field>
      </form>

      {!editing && (
        <p className="m-0 mt-4 text-xs text-text-muted">
          Documents are pushed with <span className="mono">PUT /beacon/api/projects/{projectId}/documents/{'{key}/{path}'}</span>.
        </p>
      )}

      {saveError != null && (
        <Banner
          className="mt-4"
          tone="crit"
          icon={<AlertTriangle />}
          title="The push source was not saved"
          sub={saveError}
        />
      )}
    </Dialog>
  );
}
