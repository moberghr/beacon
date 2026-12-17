import * as React from 'react';
import { Link } from 'react-router-dom';
import type { LucideIcon } from 'lucide-react';
import { cn } from '@/lib/utils';
import { formatNumber } from '@/lib/format';

/**
 * The top of every page: an icon tile, where the page sits, its title, one line about it, and its actions.
 * It stays at the top of the viewport while the page scrolls, and publishes its height as `--page-head` so a
 * table head below it can stick underneath.
 *
 * It expects the page's own `p-7` padding around it (every page uses it) and cancels that padding to reach the
 * edges of the main column.
 */
export interface PageHeaderProps {
  /** The page's icon; the same one the sidebar shows for it. */
  icon?: LucideIcon;
  title?: React.ReactNode;
  /** Where the page sits: the sidebar section, or for a detail page a link back to its list. */
  parent?: { label: string; to?: string } | { label: string; to?: string }[];
  /** Number of items the page lists; left out while it is unknown. */
  count?: number | null;
  /** One sentence about the page. */
  description?: React.ReactNode;
  /** A status mark beside the title, for detail pages. */
  status?: React.ReactNode;
  actions?: React.ReactNode;
  className?: string;

}

export function PageHeader({
  icon: Icon,
  title,
  parent,
  count,
  description,
  status,
  actions,
  className,
}: PageHeaderProps) {
  const ref = React.useRef<HTMLElement>(null);

  React.useLayoutEffect(() => {
    const element = ref.current;
    if (!element) return undefined;
    const root = document.documentElement;
    const publish = () => root.style.setProperty('--page-head', `${element.offsetHeight}px`);
    publish();
    if (typeof ResizeObserver === 'undefined') {
      return () => root.style.removeProperty('--page-head');
    }
    const observer = new ResizeObserver(publish);
    observer.observe(element);
    return () => {
      observer.disconnect();
      root.style.removeProperty('--page-head');
    };
  }, []);

  const trail = parent == null ? [] : Array.isArray(parent) ? parent : [parent];

  return (
    <header
      ref={ref}
      className={cn(
        'sticky top-0 z-20 -mx-7 -mt-7 px-7 pt-5 pb-3.5 max-rail:pl-[68px] max-rail:pr-4 max-rail:pt-4 max-rail:min-h-[72px]',
        'flex flex-wrap items-center gap-x-3.5 gap-y-2.5',
        'bg-bg/90 backdrop-blur-md',
        className,
      )}
    >
      {Icon && (
        <span
          aria-hidden
          className="hidden rail:grid shrink-0 size-10 place-items-center rounded-[11px] border border-border bg-surface text-brand-500 shadow-sm dark:text-brand-300"
        >
          <Icon className="size-[18px]" strokeWidth={1.75} />
        </span>
      )}
      <div className="min-w-0 flex-1 basis-64">
        {trail.length > 0 && (
          <nav aria-label="Breadcrumb" className="mb-0.5 flex items-center gap-1.5 text-xs leading-none text-text-subtle">
            {trail.map((item, index) => (
              <React.Fragment key={`${item.label}-${index}`}>
                {index > 0 && <span aria-hidden>/</span>}
                {item.to ? (
                  <Link to={item.to} className="rounded-xs text-text-muted hover:text-text hover:underline">
                    {item.label}
                  </Link>
                ) : (
                  <span>{item.label}</span>
                )}
              </React.Fragment>
            ))}
          </nav>
        )}
        <div className="flex flex-wrap items-center gap-x-2.5 gap-y-1">
          <h1 className="m-0 min-w-0 text-[24px] font-semibold leading-[1.15] tracking-title text-text [overflow-wrap:anywhere]">
            {title}
          </h1>
          {count != null && (
            <span className="rounded-full bg-border px-2 py-px text-sm font-medium text-text-muted tabular-nums">
              {formatNumber(count)}
            </span>
          )}
          {status}
        </div>
        {description && <p className="m-0 mt-0.5 max-w-[78ch] text-sm text-text-muted">{description}</p>}
      </div>
      {actions && <div className="flex max-w-full flex-wrap items-center gap-2">{actions}</div>}
    </header>
  );
}
