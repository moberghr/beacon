import { useState } from 'react';
import { Link } from 'react-router-dom';
import { AlertTriangle, Network, Search } from 'lucide-react';
import { DataTable, type Column } from '@/components/data/DataTable';
import { EmptyState } from '@/components/data/EmptyState';
import { tableStyles } from '@/components/data/tableStyles';
import { Card, PageHeader, Pill, SkeletonLines } from '@/components/beacon';
import { useAccess } from '@/auth/useAuth';
import { formatNumber } from '@/lib/format';
import { ProjectPicker } from '@/routes/projects/ProjectPicker';
import { useProjectDetailQuery } from '@/routes/projects/queries';
import { HostToolsSection } from './HostToolsSection';
import { SectionHead } from './McpOverviewSectionHead';
import { useMcpOverview, useMcpSavedQueryTools, type McpSavedQueryTool } from './mcpOverviewQueries';

const GRID_TEMPLATE = '1.4fr 1.4fr 2.4fr 0.9fr';

/**
 * What this deployment's MCP server serves: its built-in tools, the host's endpoints exposed as tools (for a
 * SecurityAdmin) and the saved queries exposed as tools among the queries the user reads, optionally those one
 * project holds.
 */
export default function McpOverviewPage() {
  const access = useAccess();
  const overview = useMcpOverview();
  // The gateway serves no saved-query tools (and not this list): the section is left out there, and until the mode is known.
  const showSavedQueries = !access.isLoading && !access.gatewayMode;
  const savedQueries = useMcpSavedQueryTools(showSavedQueries);
  const limit = overview.data?.savedQueryNamedToolLimit;
  const total = savedQueries.data?.totalCount;

  const projectParam = Number(savedQueries.filters.projectId);
  const projectId = Number.isInteger(projectParam) && projectParam > 0 ? projectParam : null;
  // The name of the project picked here; a project named only by the URL (a reload, a shared link) is looked up.
  const [picked, setPicked] = useState<{ id: number; name: string } | null>(null);
  const pickedName = picked != null && picked.id === projectId ? picked.name : undefined;
  const projectDetail = useProjectDetailQuery(projectId != null && pickedName == null ? projectId : undefined);
  const projectName = pickedName ?? projectDetail.data?.project?.name;

  const columns: Column<McpSavedQueryTool>[] = [
    { key: 'tool', sortKey: 'toolName', header: 'Tool', render: x => <code className="mono text-xs font-semibold text-text">{x.toolName}</code> },
    {
      key: 'query',
      sortKey: 'name',
      header: 'Query',
      render: x => <Link className="truncate text-text hover:underline" to={`/queries/${x.queryId}`}>{x.name}</Link>,
    },
    { key: 'description', header: 'Description', render: x => <span className="truncate text-text-muted" title={x.description ?? undefined}>{x.description ?? ''}</span> },
    {
      key: 'approved',
      header: 'Approved version',
      render: x => x.hasRunnableVersion
        ? <Pill tone="ok">Yes</Pill>
        : <Pill tone="warn" title="The query's active version is not approved yet, so the MCP server does not serve this tool">Waiting</Pill>,
    },
  ];

  return (
    <div className="flex flex-col gap-5 p-7">
      <PageHeader
        icon={Network}
        title="MCP overview"
        parent={{ label: 'MCP' }}
        description="What this deployment's MCP server serves to agents: built-in tools, the host's endpoints and the saved queries exposed as tools."
      />

      <section aria-labelledby="built-in-tools-heading" className="flex flex-col gap-3">
        <SectionHead
          id="built-in-tools-heading"
          title="Built-in tools"
          count={overview.data?.builtInTools.length}
          description="Beacon's own tools, as this host registered them. Every MCP caller with the Execute scope sees them."
        />
        {overview.isError ? (
          <EmptyState
            icon={<AlertTriangle />}
            title="The built-in tools could not be read"
            description={overview.error instanceof Error ? overview.error.message : 'Unknown error'}
          />
        ) : overview.data == null ? (
          <SkeletonLines lines={4} label="Loading built-in tools" />
        ) : overview.data.builtInTools.length === 0 ? (
          <EmptyState icon={<Network />} title="No built-in tool is served" description="This host registered none of Beacon's own tools." />
        ) : (
          <Card>
            <div className={tableStyles.frame}>
              <table className={tableStyles.table}>
                <thead>
                  <tr className={tableStyles.headRow}>
                    <th scope="col" className={tableStyles.headCell}>Tool</th>
                    <th scope="col" className={tableStyles.headCell}>What it does</th>
                  </tr>
                </thead>
                <tbody>
                  {overview.data.builtInTools.map(x => (
                    <tr key={x.name} className={tableStyles.row}>
                      <td className={tableStyles.cell}><code className="mono text-xs font-semibold text-text">{x.name}</code></td>
                      <td className={tableStyles.cell}>{x.title}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </Card>
        )}
      </section>

      {/* Routes and arguments of the host's endpoints: a SecurityAdmin only (an Admin holds the permission). */}
      {access.hasAnyPermission('SecurityAdmin') && <HostToolsSection />}

      {showSavedQueries && (
      <section aria-labelledby="saved-queries-heading" className="flex flex-col gap-3">
        <SectionHead
          id="saved-queries-heading"
          title="Saved queries exposed as tools"
          count={total}
          description={
            projectId != null
              ? 'Among the queries you can read, those this project holds: every data source the active version reads is linked to it. An agent working in the project sees such a tool only while the version is approved, the steps have a shape the server can run, and the agent may run queries there.'
                // The server counts an agent's tools across all its projects, so this project's count does not decide it.
                + (limit != null
                  ? ` An agent sees one tool per query until its projects together reach more than ${formatNumber(limit)} saved-query tools; then it finds them through search_saved_queries and runs them with run_saved_query.`
                  : '')
              : 'Among the queries you can read. An agent sees such a tool only while the query’s active version is approved, the steps have a shape the server can run, one project of the caller holds every data source the version reads, and the caller may run queries there.'
                + (limit != null && total != null && total > limit
                  ? ` More than ${formatNumber(limit)} are exposed, so agents find them through search_saved_queries and run them with run_saved_query.`
                  : '')
          }
        />
        <div className="flex">
          <ProjectPicker
            value={projectId}
            selectedLabel={projectName}
            clearLabel="All projects"
            placeholder="All projects"
            ariaLabel="Project of the saved-query tools"
            onSelect={x => {
              setPicked(x == null ? null : { id: x.id, name: x.name });
              savedQueries.setFilter('projectId', x == null ? '' : String(x.id));
            }}
            className="min-w-56"
          />
        </div>
        {savedQueries.isError ? (
          <EmptyState
            icon={<AlertTriangle />}
            title="The exposed queries could not be read"
            description={savedQueries.error instanceof Error ? savedQueries.error.message : 'Unknown error'}
          />
        ) : (
          <DataTable
            ariaLabel="Saved queries exposed as MCP tools"
            columns={columns}
            rows={savedQueries.items}
            {...savedQueries.tableProps}
            rowKey={x => x.queryId}
            gridTemplate={GRID_TEMPLATE}
            empty={
              projectId != null ? (
                <EmptyState
                  icon={<Search />}
                  title="No saved-query tool reaches this project"
                  description="A tool shows in a project only when its query has an active version, Beacon can tell which data sources that version reads, and every one of them is linked to the project, enabled and not a migration write target."
                />
              ) : (
                <EmptyState
                  icon={<Search />}
                  title="No query is exposed as a tool"
                  description="A SecurityAdmin exposes a saved query as an MCP tool from the query's page."
                />
              )
            }
          />
        )}
      </section>
      )}
    </div>
  );
}
