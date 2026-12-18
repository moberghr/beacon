import { formatNumber } from '@/lib/format';

/** The heading of one section of the MCP overview: its title, how many it lists, and one sentence about it. */
export function SectionHead({ id, title, count, description }: { id: string; title: string; count?: number | null; description: string }) {
  return (
    <div>
      <h2 id={id} className="m-0 text-base font-semibold text-text">
        {title}
        {count != null && <span className="ml-2 font-normal text-text-muted">{formatNumber(count)}</span>}
      </h2>
      <p className="m-0 mt-1 text-sm text-text-muted">{description}</p>
    </div>
  );
}
