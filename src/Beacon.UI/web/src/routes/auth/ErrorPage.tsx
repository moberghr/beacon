import { useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { Check, Copy } from 'lucide-react';
import { Button } from '@/components/beacon';

/**
 * Where the server sends a browser after a failure it could not show in the app. The request id, when the server
 * gave one, is what an administrator needs to find the failure in the logs, so it can be copied.
 */
export default function ErrorPage() {
  const [params] = useSearchParams();
  const requestId = params.get('requestId') || params.get('rid');
  const [copied, setCopied] = useState(false);

  const copy = async () => {
    if (!requestId) return;
    try {
      await navigator.clipboard.writeText(requestId);
      setCopied(true);
    } catch {
      // The clipboard is unavailable (permission, plain HTTP): the id stays on screen to select by hand.
      setCopied(false);
    }
  };

  return (
    <div className="flex min-h-dvh flex-col bg-surface px-6 py-6 text-text md:px-12 md:py-8">
      <div className="flex items-center gap-2.5">
        <img src={`${import.meta.env.BASE_URL}beacon-mark.svg`} alt="" aria-hidden className="size-6" />
        <span className="text-[15px] font-semibold tracking-tightish">Beacon</span>
      </div>

      <main className="mx-auto my-auto w-full max-w-[460px] py-10">
        <h1 className="m-0 text-[28px] font-semibold leading-[1.15] tracking-title">Something went wrong</h1>
        <p className="m-0 mt-2 text-sm text-text-muted">
          Beacon could not finish that request. Go back and try again; if it keeps happening,
          {requestId ? ' give an administrator the request id below.' : ' tell an administrator what you were doing.'}
        </p>

        {requestId && (
          <div className="mt-5 flex items-center gap-3 rounded-md border border-border bg-surface-sunk px-3.5 py-2.5">
            <div className="min-w-0 flex-1">
              <div className="text-xs text-text-muted">Request id</div>
              <div className="mono break-all text-sm text-text">{requestId}</div>
            </div>
            <Button variant="ghost" size="sm" onClick={copy} icon={copied ? <Check /> : <Copy />}>
              {copied ? 'Copied' : 'Copy'}
            </Button>
          </div>
        )}

        <div className="mt-6 flex flex-wrap gap-2">
          <Link to="/home">
            <Button variant="primary">Back to Beacon</Button>
          </Link>
          <Button variant="secondary" onClick={() => window.history.back()}>
            Go back
          </Button>
        </div>
      </main>
    </div>
  );
}
