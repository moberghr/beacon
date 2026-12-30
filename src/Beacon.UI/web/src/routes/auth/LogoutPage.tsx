import { useEffect, useState } from 'react';
import { Link, useLocation } from 'react-router-dom';
import { useQueryClient } from '@tanstack/react-query';
import { beaconApi, apiResult } from '@/api/client';
import { redirectToExternalLogout } from '@/auth/externalLogin';
import { authQueryOptions } from '@/auth/useAuth';
import { AUTH_QUERY_KEY, UNAUTHENTICATED_USER } from '@/lib/queryClient';
import { disconnectBeaconHub } from '@/lib/useHubEvent';
import {
  AuthLayout,
  AuthAlert,
  AuthSpinner,
  AuthSubmit,
  authLinkButtonClass,
  authSecondaryLinkClass,
} from './AuthLayout';

/** Router state the app sets when it sends the user to /logout itself (e.g. the "Sign out" link). */
interface LogoutState {
  fromApp?: boolean;
}

/**
 * Ends the Beacon session. When the app itself navigated here, sign-out starts at once; a visit from anywhere else
 * (a link on another site, a typed URL) asks for a click first, so a link alone can never sign a user out. Where the
 * host owns the session and names its sign-out page, the browser is sent there instead.
 */
export default function LogoutPage() {
  const location = useLocation();
  const fromApp = (location.state as LogoutState | null)?.fromApp === true;
  const [confirmed, setConfirmed] = useState(fromApp);
  const [done, setDone] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const queryClient = useQueryClient();

  useEffect(() => {
    if (!confirmed) return;
    let cancelled = false;
    void (async () => {
      // Usually cached. When it cannot be read, Beacon's own session is ended as usual.
      const user = await queryClient.ensureQueryData(authQueryOptions).catch(() => null);
      if (user?.externalLogin?.logoutUrl) {
        redirectToExternalLogout(user.externalLogin.logoutUrl);
        return;
      }
      try {
        await apiResult(beaconApi().POST('/beacon/api/auth/logout'));
      } catch (e) {
        if (!cancelled) setError(e instanceof Error ? e.message : 'Sign-out failed');
      } finally {
        // Reset cached auth state and drop the previous user's data so a re-login (or the
        // "Back to sign in" link) never renders stale, still-"authenticated" cache entries.
        queryClient.setQueryData(AUTH_QUERY_KEY, UNAUTHENTICATED_USER);
        queryClient.clear();
        // The realtime connection was opened for the user who just signed out.
        void disconnectBeaconHub();
        if (!cancelled) setDone(true);
      }
    })();
    return () => {
      cancelled = true;
    };
  }, [confirmed, queryClient]);

  if (!confirmed) {
    return (
      <AuthLayout
        title="Sign out of Beacon?"
        subtitle="This ends your Beacon session in this browser."
      >
        <div className="flex flex-wrap items-center gap-2">
          <AuthSubmit type="button" className="mt-0!" onClick={() => setConfirmed(true)}>
            Sign out
          </AuthSubmit>
          <Link to="/" className={authSecondaryLinkClass()}>
            Stay signed in
          </Link>
        </div>
      </AuthLayout>
    );
  }

  return (
    <AuthLayout
      title={
        done && !error ? (
          'You are signed out'
        ) : done && error ? (
          'Sign-out failed'
        ) : (
          'Signing out…'
        )
      }
      subtitle={
        !done
          ? 'Clearing your Beacon session.'
          : !error
            ? 'Your session has been cleared in this browser.'
            : 'Beacon could not clear your session. Close the browser to end it, or sign in again.'
      }
    >
      {!done && (
        <div
          className="flex max-w-[440px] items-center justify-center gap-3 rounded-md border border-border bg-surface px-4 py-3.5 shadow-sm"
          aria-live="polite"
        >
          <AuthSpinner brand />
          <span className="text-sm text-text-muted">Clearing your session…</span>
        </div>
      )}

      {done && error && <AuthAlert tone="error">{error}</AuthAlert>}

      {done && (
        <Link to="/login" className={authLinkButtonClass()}>
          Back to sign in
        </Link>
      )}
    </AuthLayout>
  );
}
