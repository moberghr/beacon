import { Link, useLocation } from 'react-router-dom';
import { Compass } from 'lucide-react';
import { Button, PageHeader } from '@/components/beacon';
import { useAccess } from '@/auth/useAuth';
import { GATEWAY_LANDING_PATH } from '@/auth/RequireFullBeacon';

/** Shown inside the shell for an address no page answers, so the sidebar and the way back stay on screen. */
export default function NotFoundPage() {
  const location = useLocation();
  const access = useAccess();
  const home = access.gatewayMode ? GATEWAY_LANDING_PATH : '/home';
  return (
    <div className="flex flex-col gap-5 p-7">
      <PageHeader
        icon={Compass}
        title="Page not found"
        description="Nothing in Beacon answers this address. It may have been moved or removed, or the link was mistyped."
      />
      <div className="flex max-w-[640px] flex-col items-start gap-4 rounded-lg border border-border bg-surface p-5">
        <p className="m-0 text-sm text-text-muted">
          The address was <span className="mono break-all text-text">{location.pathname}</span>
        </p>
        <Link to={home}>
          <Button variant="primary">{access.gatewayMode ? 'Go to MCP Audit' : 'Go to Home'}</Button>
        </Link>
      </div>
    </div>
  );
}
