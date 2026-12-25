import { useEffect, useState, type FormEvent } from 'react';
import { AlertTriangle, PlugZap } from 'lucide-react';
import { Banner, Button, Field, Input, Pill, Select } from '@/components/beacon';
import { Dialog } from '@/components/ui/Dialog';
import { describeError } from '@/lib/api';
import { WebsiteReadMode } from '@/lib/enums';
import {
  useCreateWebsiteSource,
  useTestWebsiteSource,
  useUpdateWebsiteSource,
  type KnowledgeSourceEntry,
  type KnowledgeSourceTestResult,
  type WebsiteSourceInput,
} from './queries';

/** At most this many characters in a name, as the server stores it. */
const MAX_NAME_LENGTH = 200;

type FormErrors = Partial<Record<'name' | 'baseUrl', string>>;

const EMPTY: WebsiteSourceInput = { name: '', baseUrl: '', mode: WebsiteReadMode.StartUrl };

/** A website test's answer in plain words, per status code. */
export function describeWebsiteTestStatus(status: string): string {
  switch (status) {
    case 'ok':
      return 'Connected. Beacon may read this address.';
    case 'unauthorized':
    case 'forbidden':
      return 'The site refused the request or asks for a sign-in. Beacon reads public pages only.';
    case 'not_found':
      return 'The site has no page or sitemap at this address. Check the address.';
    case 'unreachable':
      return 'Beacon could not reach the site. Check the address; if it is right, ask your administrator whether Beacon may connect to this host.';
    case 'rate_limited':
      return 'The site is limiting requests right now. Try again later.';
    case 'redirected':
      return 'The site redirects to an address this source does not cover. Enter the address it leads to.';
    case 'robots_disallowed':
      return "The site's robots.txt does not allow Beacon to read this address.";
    case 'robots_unreadable':
      return "The site's robots.txt could not be read, so Beacon reads nothing else. Try again later.";
    case 'no_pages':
      return 'The sitemap lists no page on its own host. Enter the sitemap of the host whose pages you want.';
    case 'unexpected_response':
      return 'The answer was not a web page or a sitemap Beacon can read. Check the address and how the pages are found.';
    default:
      return 'The test ended with a result Beacon does not know. Try again, or ask your administrator to check the server log.';
  }
}

function isHttpsUrl(value: string): boolean {
  try {
    return new URL(value).protocol === 'https:';
  } catch {
    return false;
  }
}

function validate(values: WebsiteSourceInput): FormErrors {
  const errors: FormErrors = {};
  if (values.name === '') {
    errors.name = 'Enter a name.';
  }
  if (!isHttpsUrl(values.baseUrl)) {
    errors.baseUrl = 'Enter the address starting with https://, for example https://docs.example.com/.';
  }
  return errors;
}

interface WebsiteSourceDialogProps {
  open: boolean;
  projectId: number;
  /** The source to edit; null adds a new one. */
  source: KnowledgeSourceEntry | null;
  onClose: () => void;
}

/**
 * Adds or edits a website source: an address and how its pages are found. Like a Confluence source it is tested once saved,
 * here with the values in the form or on its row.
 */
export function WebsiteSourceDialog({ open, projectId, source, onClose }: WebsiteSourceDialogProps) {
  const editing = source != null;
  const [values, setValues] = useState<WebsiteSourceInput>(EMPTY);
  const [errors, setErrors] = useState<FormErrors>({});
  const [saveError, setSaveError] = useState<string | null>(null);
  const [testResult, setTestResult] = useState<KnowledgeSourceTestResult | null>(null);
  const [testError, setTestError] = useState<string | null>(null);
  const create = useCreateWebsiteSource(projectId);
  const update = useUpdateWebsiteSource(projectId);
  const test = useTestWebsiteSource();

  useEffect(() => {
    if (!open) {
      return;
    }
    setValues(
      source
        ? { name: source.name, baseUrl: source.baseUrl ?? '', mode: source.websiteMode ?? WebsiteReadMode.StartUrl }
        : EMPTY,
    );
    setErrors({});
    setSaveError(null);
    setTestResult(null);
    setTestError(null);
  }, [open, source]);

  const change = (changed: Partial<WebsiteSourceInput>) => {
    setValues((previous) => ({ ...previous, ...changed }));
    setTestResult(null);
    setTestError(null);
  };

  /** The values to send, or null when the form shows what is wrong with them. */
  const checked = (): WebsiteSourceInput | null => {
    const input = { ...values, name: values.name.trim(), baseUrl: values.baseUrl.trim() };
    const found = validate(input);
    setErrors(found);
    return Object.keys(found).length > 0 ? null : input;
  };

  const saving = create.isPending || update.isPending;
  const isSitemap = values.mode === WebsiteReadMode.Sitemap;
  const disabled = source?.disabledTime != null;

  const onSubmit = async (event: FormEvent) => {
    event.preventDefault();
    const input = checked();
    if (input == null) {
      return;
    }
    setSaveError(null);
    try {
      if (source) {
        await update.mutateAsync({ id: source.id, input });
      } else {
        await create.mutateAsync(input);
      }
      onClose();
    } catch (err) {
      setSaveError(describeError(err, editing ? 'Saving the website failed' : 'Adding the website failed'));
    }
  };

  const onTest = async () => {
    const input = checked();
    if (source == null || input == null) {
      return;
    }
    setTestResult(null);
    setTestError(null);
    try {
      setTestResult(await test.mutateAsync({ id: source.id, overrides: { baseUrl: input.baseUrl, mode: input.mode } }));
    } catch (err) {
      setTestError(describeError(err, 'The connection test could not run'));
    }
  };

  return (
    <Dialog
      open={open}
      onClose={onClose}
      size="md"
      title={editing ? 'Edit website' : 'Add a website'}
      sub="Beacon imports the public pages of one website into the project, where agents read them as documentation."
      footer={
        <>
          <Button type="button" onClick={onClose} disabled={saving}>
            Cancel
          </Button>
          <Button type="submit" form="website-source-form" variant="primary" disabled={saving}>
            {saving ? 'Saving…' : editing ? 'Save changes' : 'Add website'}
          </Button>
        </>
      }
    >
      <form id="website-source-form" onSubmit={onSubmit} noValidate className="flex flex-col gap-4">
        <Field label="Name" htmlFor="ws-name" hint="How the source is listed in this project.">
          <Input
            id="ws-name"
            value={values.name}
            onChange={(x) => change({ name: x.target.value })}
            aria-invalid={!!errors.name}
            maxLength={MAX_NAME_LENGTH}
          />
          {errors.name && <span className="text-xs text-crit">{errors.name}</span>}
        </Field>

        <Field
          label="How the pages are found"
          htmlFor="ws-mode"
          hint={
            isSitemap
              ? 'Reads the pages the sitemap lists on its own host. The better choice for a large site.'
              : 'Follows the links from the start address and reads the pages below it.'
          }
        >
          <Select
            id="ws-mode"
            value={values.mode}
            onChange={(x) => change({ mode: Number(x.target.value) as WebsiteReadMode })}
          >
            <option value={WebsiteReadMode.StartUrl}>From a start address</option>
            <option value={WebsiteReadMode.Sitemap}>From a sitemap</option>
          </Select>
        </Field>

        <Field
          label={isSitemap ? 'Sitemap address' : 'Start address'}
          htmlFor="ws-url"
          hint="It must start with https://. Pages on other hosts are not read."
        >
          <Input
            id="ws-url"
            type="url"
            value={values.baseUrl}
            onChange={(x) => change({ baseUrl: x.target.value })}
            placeholder={isSitemap ? 'https://docs.example.com/sitemap.xml' : 'https://docs.example.com/guide/'}
            aria-invalid={!!errors.baseUrl}
          />
          {errors.baseUrl && <span className="text-xs text-crit">{errors.baseUrl}</span>}
        </Field>
      </form>

      <p className="m-0 mt-4 text-xs text-text-muted">
        Beacon signs in nowhere, runs no JavaScript and follows the site's robots.txt.
        {!editing && " After you save, test the connection and start a sync from the source's row."}
      </p>

      {editing && (
        <div className="mt-5 flex flex-col gap-2 border-t border-border pt-4">
          <div className="flex flex-wrap items-center gap-2">
            <Button
              type="button"
              size="sm"
              icon={<PlugZap />}
              onClick={() => void onTest()}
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
              {describeWebsiteTestStatus(testResult.status)}
            </p>
          )}
          {testError != null && (
            <p className="m-0 text-xs text-crit" role="status">
              {testError}
            </p>
          )}
        </div>
      )}

      {saveError != null && (
        <Banner className="mt-4" tone="crit" icon={<AlertTriangle />} title="The website was not saved" sub={saveError} />
      )}
    </Dialog>
  );
}
