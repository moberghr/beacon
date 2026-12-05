import { useEffect, useState, type ChangeEvent, type FormEvent } from 'react';
import { AlertTriangle, PlugZap } from 'lucide-react';
import { Banner, Button, Field, Input, Modal, ModalBody, ModalFooter, ModalHeader, Pill } from '@/components/beacon';
import { describeError } from '@/lib/api';
import {
  useCreateKnowledgeSource,
  useTestKnowledgeSource,
  useUpdateKnowledgeSource,
  type KnowledgeSourceEntry,
  type KnowledgeSourceInput,
  type KnowledgeSourceTestResult,
} from './queries';

/** At most this many characters in a name, as the server stores it. */
const MAX_NAME_LENGTH = 200;

interface FormValues {
  name: string;
  baseUrl: string;
  spaceKeys: string;
  labels: string;
  rootPageId: string;
  email: string;
  apiToken: string;
}

type FormErrors = Partial<Record<keyof FormValues, string>>;

const EMPTY: FormValues = {
  name: '',
  baseUrl: '',
  spaceKeys: '',
  labels: '',
  rootPageId: '',
  email: '',
  apiToken: '',
};

/** The connection test's answer in plain words, per status code. */
export function describeTestStatus(status: string): string {
  switch (status) {
    case 'ok':
      return 'Connected. Beacon signed in and can read the spaces.';
    case 'unauthorized':
      return 'The site refused the e-mail or API token. Check both, enter them again and save.';
    case 'forbidden':
      return 'The account signed in but may not read these spaces. Give it access in Confluence, or change the space keys.';
    case 'not_found':
      return 'A space or the site was not found. Check the site URL and the space keys.';
    case 'unreachable':
      return 'Beacon could not reach the site. Check the URL; if it is right, ask your administrator whether Beacon may connect to this host.';
    case 'unexpected_response':
      return 'The site answered, but not as Confluence does. Check that the URL is the address of your Confluence site.';
    case 'credentials_unreadable':
      return 'The stored credentials could not be read. Enter the e-mail and API token again and save.';
    default:
      return 'The test ended with a result Beacon does not know. Try again, or ask your administrator to check the server log.';
  }
}

/** Space keys and labels are typed as one list: commas or spaces separate them; duplicates are dropped. */
function splitList(value: string): string[] {
  return [
    ...new Set(
      value
        .split(/[\s,]+/)
        .map((x) => x.trim())
        .filter((x) => x !== ''),
    ),
  ];
}

/** Labels may hold spaces, so only commas separate them. */
function splitLabels(value: string): string[] {
  return [
    ...new Set(
      value
        .split(',')
        .map((x) => x.trim())
        .filter((x) => x !== ''),
    ),
  ];
}

function isHttpsUrl(value: string): boolean {
  try {
    return new URL(value).protocol === 'https:';
  } catch {
    return false;
  }
}

function validate(values: FormValues, editing: boolean): FormErrors {
  const errors: FormErrors = {};
  const name = values.name.trim();
  if (name === '') {
    errors.name = 'Enter a name.';
  } else if (name.length > MAX_NAME_LENGTH) {
    errors.name = `The name may be at most ${MAX_NAME_LENGTH} characters long.`;
  }
  if (!isHttpsUrl(values.baseUrl.trim())) {
    errors.baseUrl = 'Enter the site address starting with https://, for example https://example.atlassian.net.';
  }
  if (splitList(values.spaceKeys).length === 0) {
    errors.spaceKeys = 'Enter at least one space key.';
  }
  const rootPageId = values.rootPageId.trim();
  if (rootPageId !== '' && !/^\d{1,20}$/.test(rootPageId)) {
    errors.rootPageId = 'A page id is 1 to 20 digits. Leave it empty to import every page of the spaces.';
  }
  const hasEmail = values.email.trim() !== '';
  const hasToken = values.apiToken.trim() !== '';
  if (!editing && !hasEmail) {
    errors.email = 'Enter the e-mail of the Confluence account.';
  }
  if (!editing && !hasToken) {
    errors.apiToken = 'Enter the API token of the Confluence account.';
  }
  if (editing && hasEmail !== hasToken) {
    const message =
      'Enter both the e-mail and the API token to replace the credentials, or leave both empty to keep them.';
    errors[hasEmail ? 'apiToken' : 'email'] = message;
  }
  return errors;
}

function toInput(values: FormValues): KnowledgeSourceInput {
  const rootPageId = values.rootPageId.trim();
  const email = values.email.trim();
  const apiToken = values.apiToken.trim();
  return {
    name: values.name.trim(),
    baseUrl: values.baseUrl.trim(),
    spaceKeys: splitList(values.spaceKeys),
    labelFilter: splitLabels(values.labels),
    rootPageId: rootPageId === '' ? null : rootPageId,
    email: email === '' ? null : email,
    apiToken: apiToken === '' ? null : apiToken,
  };
}

interface KnowledgeSourceDialogProps {
  open: boolean;
  projectId: number;
  /** The source to edit; null adds a new one. */
  source: KnowledgeSourceEntry | null;
  onClose: () => void;
}

/**
 * Adds or edits a project's Confluence knowledge source. The API token is write-only: it is never shown and never
 * prefilled; on an edit, leaving the e-mail and token empty keeps the stored ones. A connection is tested against a saved
 * source only, so the test is offered while editing (with the values in the form) and on the source's row.
 */
export function KnowledgeSourceDialog({ open, projectId, source, onClose }: KnowledgeSourceDialogProps) {
  const editing = source != null;
  const [values, setValues] = useState<FormValues>(EMPTY);
  const [errors, setErrors] = useState<FormErrors>({});
  const [saveError, setSaveError] = useState<string | null>(null);
  const [testResult, setTestResult] = useState<KnowledgeSourceTestResult | null>(null);
  const [testError, setTestError] = useState<string | null>(null);
  const create = useCreateKnowledgeSource(projectId);
  const update = useUpdateKnowledgeSource(projectId);
  const test = useTestKnowledgeSource();

  // Every open starts from the stored settings (or empty); the credentials always start empty.
  useEffect(() => {
    if (!open) {
      return;
    }
    setValues(
      source
        ? {
            ...EMPTY,
            name: source.name,
            baseUrl: source.baseUrl,
            spaceKeys: source.spaceKeys.join(', '),
            labels: source.labelFilter.join(', '),
            rootPageId: source.rootPageId ?? '',
          }
        : EMPTY,
    );
    setErrors({});
    setSaveError(null);
    setTestResult(null);
    setTestError(null);
  }, [open, source]);

  const set = (field: keyof FormValues) => (event: ChangeEvent<HTMLInputElement>) => {
    const value = event.target.value;
    setValues((previous) => ({ ...previous, [field]: value }));
    setTestResult(null);
    setTestError(null);
  };

  const saving = create.isPending || update.isPending;

  const onSubmit = async (event: FormEvent) => {
    event.preventDefault();
    const found = validate(values, editing);
    setErrors(found);
    if (Object.keys(found).length > 0) {
      return;
    }
    setSaveError(null);
    try {
      if (source) {
        await update.mutateAsync({ id: source.id, input: toInput(values) });
      } else {
        await create.mutateAsync(toInput(values));
      }
      onClose();
    } catch (err) {
      setSaveError(
        describeError(err, editing ? 'Saving the knowledge source failed' : 'Adding the knowledge source failed'),
      );
    }
  };

  // Tests the values in the form against the saved source: site and spaces always, credentials only when both are given.
  const onTest = async () => {
    if (!source) {
      return;
    }
    const found = validate(values, true);
    setErrors(found);
    if (Object.keys(found).length > 0) {
      return;
    }
    const input = toInput(values);
    setTestResult(null);
    setTestError(null);
    try {
      setTestResult(
        await test.mutateAsync({
          id: source.id,
          overrides: {
            baseUrl: input.baseUrl,
            spaceKeys: input.spaceKeys,
            email: input.email,
            apiToken: input.apiToken,
          },
        }),
      );
    } catch (err) {
      setTestError(describeError(err, 'The connection test could not run'));
    }
  };

  const disabled = source?.disabledTime != null;

  return (
    <Modal
      open={open}
      onClose={onClose}
      width={600}
      ariaLabel={editing ? `Edit ${source.name}` : 'Add a knowledge source'}
    >
      <ModalHeader
        variant="nodes"
        emphasis={editing ? 'Edit knowledge source' : 'Add a knowledge source'}
        sub="Beacon imports the pages of these Confluence spaces into the project, where agents read them as documentation."
        onClose={onClose}
      />
      <ModalBody>
        <form id="knowledge-source-form" onSubmit={onSubmit} noValidate className="flex flex-col gap-4">
          <Field label="Name" htmlFor="ks-name" hint="How the source is listed in this project.">
            <Input
              id="ks-name"
              value={values.name}
              onChange={set('name')}
              aria-invalid={!!errors.name}
              maxLength={MAX_NAME_LENGTH}
            />
            {errors.name && <span className="text-xs text-crit">{errors.name}</span>}
          </Field>

          <Field
            label="Site URL"
            htmlFor="ks-url"
            hint="The address of your Confluence site. It must start with https://."
          >
            <Input
              id="ks-url"
              type="url"
              value={values.baseUrl}
              onChange={set('baseUrl')}
              placeholder="https://example.atlassian.net"
              aria-invalid={!!errors.baseUrl}
            />
            {errors.baseUrl && <span className="text-xs text-crit">{errors.baseUrl}</span>}
          </Field>

          <Field label="Space keys" htmlFor="ks-spaces" hint="Separate several keys with commas, for example ENG, OPS.">
            <Input
              id="ks-spaces"
              value={values.spaceKeys}
              onChange={set('spaceKeys')}
              aria-invalid={!!errors.spaceKeys}
            />
            {errors.spaceKeys && <span className="text-xs text-crit">{errors.spaceKeys}</span>}
          </Field>

          <Field
            label="Labels (optional)"
            htmlFor="ks-labels"
            hint="Only pages with at least one of these labels are imported. Leave empty for every page."
          >
            <Input id="ks-labels" value={values.labels} onChange={set('labels')} aria-invalid={!!errors.labels} />
            {errors.labels && <span className="text-xs text-crit">{errors.labels}</span>}
          </Field>

          <Field
            label="Root page id (optional)"
            htmlFor="ks-root"
            hint="Only this page and the pages below it are imported."
          >
            <Input
              id="ks-root"
              inputMode="numeric"
              value={values.rootPageId}
              onChange={set('rootPageId')}
              aria-invalid={!!errors.rootPageId}
            />
            {errors.rootPageId && <span className="text-xs text-crit">{errors.rootPageId}</span>}
          </Field>

          <Field
            label="Account e-mail"
            htmlFor="ks-email"
            hint={
              editing
                ? 'Leave the e-mail and API token empty to keep the stored credentials.'
                : 'The Confluence account Beacon reads the pages as.'
            }
          >
            <Input
              id="ks-email"
              type="email"
              autoComplete="off"
              value={values.email}
              onChange={set('email')}
              aria-invalid={!!errors.email}
            />
            {errors.email && <span className="text-xs text-crit">{errors.email}</span>}
          </Field>

          <Field
            label="API token"
            htmlFor="ks-token"
            hint="Beacon encrypts the token before storing it and never shows it again."
          >
            <Input
              id="ks-token"
              type="password"
              autoComplete="new-password"
              value={values.apiToken}
              onChange={set('apiToken')}
              aria-invalid={!!errors.apiToken}
            />
            {errors.apiToken && <span className="text-xs text-crit">{errors.apiToken}</span>}
          </Field>
        </form>

        {editing && (
          <div className="mt-5 flex flex-col gap-2 border-t border-border pt-4">
            <div className="flex flex-wrap items-center gap-2">
              <Button
                type="button"
                size="sm"
                icon={<PlugZap />}
                onClick={onTest}
                disabled={disabled || test.isPending || saving}
              >
                {test.isPending ? 'Testing…' : 'Test connection'}
              </Button>
              {testResult?.success === true && <Pill tone="ok">Connected</Pill>}
              {testResult != null && !testResult.success && <Pill tone="crit">Failed</Pill>}
              {testResult == null && testError == null && (
                <span className="text-xs text-text-muted">
                  {disabled
                    ? 'Enable the source to test its connection.'
                    : 'Tests the values above against the site. Nothing is saved.'}
                </span>
              )}
            </div>
            {testResult != null && (
              <p className={testResult.success ? 'm-0 text-xs text-ok' : 'm-0 text-xs text-crit'} role="status">
                {describeTestStatus(testResult.status)}
              </p>
            )}
            {testError != null && (
              <p className="m-0 text-xs text-crit" role="status">
                {testError}
              </p>
            )}
          </div>
        )}

        {!editing && (
          <p className="m-0 mt-4 text-xs text-text-muted">
            After you save, test the connection and start a sync from the source's row.
          </p>
        )}

        {saveError != null && (
          <Banner
            className="mt-4"
            tone="crit"
            icon={<AlertTriangle />}
            title="The knowledge source was not saved"
            sub={saveError}
          />
        )}
      </ModalBody>
      <ModalFooter>
        <Button type="button" onClick={onClose} disabled={saving}>
          Cancel
        </Button>
        <Button type="submit" form="knowledge-source-form" variant="primary" disabled={saving}>
          {saving ? 'Saving…' : editing ? 'Save changes' : 'Add source'}
        </Button>
      </ModalFooter>
    </Modal>
  );
}
