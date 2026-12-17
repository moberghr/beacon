import { forwardRef, type ReactNode, type InputHTMLAttributes, type ButtonHTMLAttributes } from 'react';

export interface AuthLayoutProps {
  /** The page's heading. */
  title: ReactNode;
  /** One or two sentences under the heading. */
  subtitle?: ReactNode;
  /** Form or status content. */
  children: ReactNode;
  /** The statement on the brand panel; the default says what Beacon does. */
  leadTitle?: ReactNode;
  leadSub?: ReactNode;
}

/**
 * The frame of the pages a signed-out visitor sees: /login, /logout and /setup.
 *
 * The form comes first, in the document and on a phone. From `md` up a brand panel sits beside it: one statement on
 * Moberg blue over a still signal drawing. It shows nothing about the deployment (no version, no status, no clock):
 * a visitor is not signed in.
 */
export function AuthLayout({ title, subtitle, children, leadTitle, leadSub }: AuthLayoutProps) {
  return (
    <div className="grid min-h-dvh grid-cols-1 bg-surface text-text md:grid-cols-[minmax(420px,0.9fr)_minmax(0,1.1fr)]">
      <main className="flex flex-col px-6 py-6 md:px-12 md:py-8">
        <div className="flex items-center gap-2.5">
          <img src={`${import.meta.env.BASE_URL}beacon-mark.svg`} alt="" aria-hidden className="size-6" />
          <span className="text-[15px] font-semibold tracking-tightish">Beacon</span>
        </div>

        <div className="mx-auto my-auto w-full max-w-[380px] py-10">
          <header className="mb-6">
            <h1 className="m-0 text-[28px] font-semibold leading-[1.15] tracking-title">{title}</h1>
            {subtitle && <p className="m-0 mt-2 text-sm text-text-muted">{subtitle}</p>}
          </header>

          {children}
        </div>
      </main>

      <aside
        aria-hidden
        className="relative isolate hidden overflow-hidden bg-[#430cda] text-white md:flex md:flex-col md:justify-end md:p-12"
      >
        {/* A still drawing of the signal a beacon sends: arcs widening from one point. No animation. */}
        <svg
          className="pointer-events-none absolute inset-0 -z-10 size-full"
          viewBox="0 0 800 900"
          preserveAspectRatio="xMaxYMin slice"
        >
          <g fill="none" stroke="white">
            {[90, 180, 280, 390, 510, 640, 780, 930].map((radius, index) => (
              <circle key={radius} cx="800" cy="0" r={radius} strokeOpacity={0.34 - index * 0.035} strokeWidth="1.25" />
            ))}
          </g>
          <circle cx="800" cy="0" r="34" fill="white" fillOpacity="0.92" />
        </svg>

        <div className="max-w-[520px]">
          <p className="m-0 text-[34px] font-semibold leading-[1.12] tracking-title text-balance">
            {leadTitle ?? 'Queries that watch your data, and tell people when it changes.'}
          </p>
          <p className="m-0 mt-4 max-w-[420px] text-[15px] leading-[1.55] text-white/75">
            {leadSub ?? 'Write a query once. Beacon runs it on a schedule and notifies the people who need to know.'}
          </p>
        </div>
      </aside>
    </div>
  );
}

/** Field label for auth forms. */
export function AuthLabel({ children }: { children: ReactNode }) {
  return <span className="text-sm font-medium text-text">{children}</span>;
}

/**
 * Icon-prefixed text field with an optional trailing "Show / Hide" reveal
 * toggle — icon well, focus ring, and reveal button built from Tailwind +
 * Beacon tokens.
 */
export interface AuthFieldProps extends InputHTMLAttributes<HTMLInputElement> {
  icon: ReactNode;
  reveal?: { shown: boolean; onToggle: () => void };
}

export const AuthField = forwardRef<HTMLInputElement, AuthFieldProps>(
  ({ icon, reveal, className, ...props }, ref) => (
    <div className="relative flex items-center rounded-sm border border-border-strong bg-surface transition-colors focus-within:border-brand-500 focus-within:outline-solid focus-within:outline-2 focus-within:outline-offset-1 focus-within:outline-brand-500 dark:focus-within:border-brand-300 dark:focus-within:outline-brand-300">
      <span className="pointer-events-none absolute left-[11px] text-text-subtle [&>svg]:block">
        {icon}
      </span>
      <input
        ref={ref}
        className={`min-w-0 flex-1 border-0 bg-transparent py-2.5 pl-[34px] pr-3 text-sm text-text outline-hidden focus-visible:outline-hidden placeholder:text-text-subtle ${className ?? ''}`}
        {...props}
      />
      {reveal && (
        <button
          type="button"
          onClick={reveal.onToggle}
          aria-label={reveal.shown ? 'Hide password' : 'Show password'}
          className="cursor-pointer bg-transparent px-3 text-sm font-medium text-text-muted hover:text-text"
        >
          {reveal.shown ? 'Hide' : 'Show'}
        </button>
      )}
    </div>
  ),
);
AuthField.displayName = 'AuthField';

/** Field-level validation message. */
export function AuthFieldError({ children }: { children: ReactNode }) {
  return <span className="text-sm text-crit">{children}</span>;
}

/** Small spinner used inside the submit button / logout rail. */
export function AuthSpinner({ brand = false }: { brand?: boolean }) {
  return (
    <span
      className={
        brand
          ? 'size-3 animate-spin rounded-full border-[1.6px] border-brand-500/40 border-t-brand-500'
          : 'size-3 animate-spin rounded-full border-[1.6px] border-white/35 border-t-white'
      }
    />
  );
}

/**
 * Primary full-width submit / action button for auth forms. Rendered as a
 * `<button>`; for router navigation wrap a `<Link>` with `authLinkButtonClass()`
 * at the call site instead.
 */
export function AuthSubmit({
  children,
  className,
  ...props
}: ButtonHTMLAttributes<HTMLButtonElement>) {
  return (
    <button
      type="submit"
      className={`mt-1 inline-flex items-center justify-center gap-2.5 rounded-sm border border-transparent bg-brand-500 px-3.5 py-2.5 text-sm font-semibold text-white transition-colors hover:bg-brand-600 disabled:cursor-not-allowed disabled:opacity-70 ${className ?? ''}`}
      {...props}
    >
      {children}
    </button>
  );
}

/**
 * Same visual treatment as AuthSubmit, but as a class string for use on a
 * router `<Link>`. Content-width (inline-flex) so standalone navigation links
 * hug their label rather than filling the row.
 */
export function authLinkButtonClass(extra?: string): string {
  return `mt-4 inline-flex items-center justify-center gap-2.5 rounded-sm border border-transparent bg-brand-500 px-3.5 py-2.5 text-sm font-semibold text-white no-underline transition-colors hover:bg-brand-600 ${extra ?? ''}`;
}

/** The quiet companion of `authLinkButtonClass`: the way out that changes nothing ("Stay signed in"). */
export function authSecondaryLinkClass(extra?: string): string {
  return `inline-flex items-center justify-center rounded-sm border border-border-strong bg-surface px-3.5 py-2.5 text-sm font-medium text-text no-underline transition-colors hover:bg-surface-2 ${extra ?? ''}`;
}

/** Inline form alert chip. */
export function AuthAlert({
  tone,
  children,
}: {
  tone: 'error' | 'info' | 'ok';
  children: ReactNode;
}) {
  const toneClass =
    tone === 'error'
      ? 'bg-crit-bg text-crit border-crit/40'
      : tone === 'ok'
        ? 'bg-ok-bg text-ok border-ok/40'
        : 'bg-info-bg text-info border-info/40';
  return (
    <div className={`mb-4 rounded-sm border px-3 py-2.5 text-[13px] ${toneClass}`} role="alert">
      {children}
    </div>
  );
}
