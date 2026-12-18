import { Fragment, useMemo, useState } from 'react';
import { AlertTriangle, ChevronDown, ChevronRight, Plug, RefreshCw } from 'lucide-react';
import { EmptyState } from '@/components/data/EmptyState';
import { Banner, Button, Card, Input, PageHeader, Pill, SkeletonLines } from '@/components/beacon';
import { tableStyles } from '@/components/data/tableStyles';
import { formatNumber } from '@/lib/format';
import { useHostTools, type HostTool } from './hostToolsQueries';

function matches(tool: HostTool, term: string): boolean {
  const haystack = [tool.name, tool.route, tool.description, ...tool.arguments.map(x => x.name)].join(' ').toLowerCase();
  return haystack.includes(term);
}

/** The host application's endpoints exposed as MCP tools (SecurityAdmin): what agents can call, and how. */
export default function HostToolsPage() {
  const { data, isLoading, isError, error, refetch } = useHostTools();
  const [search, setSearch] = useState('');
  const [open, setOpen] = useState<string | null>(null);

  const inventory = data?.inventory ?? null;
  const tools = useMemo(() => {
    const term = search.trim().toLowerCase();
    const all = inventory?.tools ?? [];
    return term === '' ? all : all.filter(x => matches(x, term));
  }, [inventory, search]);

  return (
    <div className="flex flex-col gap-5 p-7">
      <PageHeader
        icon={Plug}
        title="Host tools"
        parent={{ label: 'MCP' }}
        count={inventory?.tools.length ?? null}
        description="The host application's endpoints exposed as MCP tools: what the deployment exposes, not what one caller may use."
        actions={
          <Button icon={<RefreshCw />} type="button" onClick={() => refetch()} disabled={isLoading}>
            Refresh
          </Button>
        }
      />

      {isError ? (
        <EmptyState
          icon={<AlertTriangle />}
          title="Failed to load host tools"
          description={error instanceof Error ? error.message : 'Unknown error'}
        />
      ) : data != null && !data.enabled ? (
        <EmptyState
          icon={<Plug />}
          title="This host exposes no endpoint tools"
          description="The host application marks endpoints with [BeaconTool] and calls AddHostEndpointTools to expose them to MCP clients."
        />
      ) : inventory == null ? (
        <SkeletonLines lines={4} label="Loading host tools" />
      ) : (
        <>
          <Banner
            tone="info"
            icon={<Plug />}
            title={
              inventory.catalogMode
                ? 'Agents reach these tools through search_api and call_api.'
                : 'Each tool is listed to agents by its own name.'
            }
            sub={`Project '${inventory.projectName}'. Above ${formatNumber(inventory.namedToolLimit)} tools agents search instead of seeing each one. Write tools are ${inventory.writeToolsAllowed ? 'allowed' : 'not allowed'}.`}
          />

          <Input
            type="search"
            aria-label="Search host tools"
            placeholder="Search by name, route or argument"
            value={search}
            onChange={e => setSearch(e.target.value)}
            className="max-w-md"
          />

          <Card>
            {tools.length === 0 ? (
              <EmptyState
                icon={<Plug />}
                title={inventory.tools.length === 0 ? 'No endpoint is exposed as a tool' : 'No tool matches the search'}
                description=""
              />
            ) : (
              <table className={tableStyles.table}>
                <thead>
                  <tr className={tableStyles.headRow}>
                    <th className={`${tableStyles.headCell} w-8`} aria-label="Details" />
                    <th scope="col" className={tableStyles.headCell}>Tool</th>
                    <th scope="col" className={tableStyles.headCell}>Endpoint</th>
                    <th scope="col" className={tableStyles.headCell}>Access</th>
                    <th scope="col" className={tableStyles.headCell}>Arguments</th>
                  </tr>
                </thead>
                <tbody>
                  {tools.map(x => {
                    const expanded = open === x.name;
                    return (
                      <Fragment key={x.name}>
                        <tr className={tableStyles.row}>
                          <td className={tableStyles.cell}>
                            <button
                              type="button"
                              aria-expanded={expanded}
                              aria-label={`${expanded ? 'Hide' : 'Show'} details of ${x.toolName}`}
                              className="text-text-muted hover:text-text"
                              onClick={() => setOpen(expanded ? null : x.name)}
                            >
                              {expanded ? <ChevronDown size={16} /> : <ChevronRight size={16} />}
                            </button>
                          </td>
                          <td className={tableStyles.cell}>
                            <code className="font-semibold text-text">{x.toolName}</code>
                            <div className="text-text-muted">{x.description.split('\n', 1)[0]}</div>
                          </td>
                          <td className={tableStyles.cell}>
                            <code className="text-xs">
                              {x.httpMethod} {x.route}
                            </code>
                          </td>
                          <td className={tableStyles.cell}>
                            <div className="flex flex-wrap items-center gap-1.5">
                              {x.readOnly ? (
                                <Pill tone="ok">Read-only</Pill>
                              ) : (
                                <Pill tone={x.destructive ? 'crit' : 'warn'}>{x.destructive ? 'Writes, destructive' : 'Writes'}</Pill>
                              )}
                            </div>
                          </td>
                          <td className={`${tableStyles.cell} text-text-muted`}>
                            {x.arguments.length === 0 ? 'None' : x.arguments.map(y => y.name).join(', ')}
                          </td>
                        </tr>
                        {expanded && (
                          <tr className="border-b border-border bg-surface-2">
                            <td />
                            <td colSpan={4} className="px-3 py-3">
                              <p className="mb-2 whitespace-pre-wrap text-text-muted">{x.description}</p>
                              {x.arguments.length === 0 ? (
                                <p className="text-text-muted">This tool takes no arguments.</p>
                              ) : (
                                <ul className="flex flex-col gap-1">
                                  {x.arguments.map(y => (
                                    <li key={y.name}>
                                      <code className="font-semibold text-text">{y.name}</code>{' '}
                                      <span className="text-text-subtle">
                                        {[y.type, y.source.toLowerCase(), y.required ? 'required' : 'optional']
                                          .filter(Boolean)
                                          .join(', ')}
                                      </span>
                                      {y.description && <span className="text-text-muted"> — {y.description}</span>}
                                      {y.properties.length > 0 && (
                                        <div className="text-xs text-text-muted">Properties: {y.properties.join(', ')}</div>
                                      )}
                                    </li>
                                  ))}
                                </ul>
                              )}
                              {x.boundFromCaller.length > 0 && (
                                <p className="mt-2 text-xs text-text-muted">
                                  Filled from the caller, never by the agent: {x.boundFromCaller.join(', ')}
                                </p>
                              )}
                            </td>
                          </tr>
                        )}
                      </Fragment>
                    );
                  })}
                </tbody>
              </table>
            )}
          </Card>

          {inventory.notExposed.length > 0 && (
            <Card>
              <div className="flex flex-col gap-2 p-4">
                <h2 className="text-sm font-semibold text-text">
                  Marked endpoints that are not exposed ({formatNumber(inventory.notExposed.length)})
                </h2>
                <ul className="flex list-disc flex-col gap-1 pl-5 text-sm text-text-muted">
                  {inventory.notExposed.map(x => (
                    <li key={x}>{x}</li>
                  ))}
                </ul>
              </div>
            </Card>
          )}
        </>
      )}
    </div>
  );
}
