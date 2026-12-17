import type { ReactNode } from 'react';
import { Banner, Pill } from '@/components/beacon';
import { useMcpCallerConfiguration, type McpCallerConfiguration } from './queries';

/**
 * Who may call MCP with a bearer token, as the deployment configured it (`Beacon:Mcp:Callers`). Read only: these
 * settings decide who is admitted at all, so only the host's configuration changes them.
 */
export function McpCallerConfigurationPanel() {
  const { data, isLoading, isError } = useMcpCallerConfiguration();

  if (isLoading) {
    return <p className="m-0 text-sm text-text-muted">Loading the caller configuration…</p>;
  }

  if (isError || !data) {
    return <Banner tone="warn" title="The caller configuration could not be loaded" sub="Try again in a moment." />;
  }

  return (
    <div className="flex flex-col gap-4">
      <p className="m-0 text-xs text-text-muted">
        Set by the deployment (<span className="mono">Beacon:Mcp:Callers</span> and the bearer token validation). Nobody
        can change it here, an Admin included; only the host&apos;s configuration can. A token that is refused is logged
        and recorded in the security audit trail as <span className="mono">auth.mcp_caller_refused</span> with its reason.
      </p>

      <StateBanner data={data} />

      <Section title="Tokens">
        <Row label="Bearer tokens">
          <OnOff on={data.bearerEnabled} />
        </Row>
        <Row label="Issuers">
          <Values values={data.issuers} empty="None configured" />
        </Row>
        <Row label="Audiences">
          <Values values={data.audiences} empty="None configured" />
        </Row>
        <Row label="Allowed tenants">
          <Values values={data.allowedTenants} empty="None: every token is refused" />
        </Row>
      </Section>

      <Section title="Users">
        <Row label="User tokens">
          <OnOff on={data.users.enabled} />
        </Row>
        <Row label="Required app roles">
          <Values values={data.users.requiredRoles} empty="None" />
        </Row>
        <Row label="Required groups">
          <Values values={data.users.requiredGroups} empty="None" />
        </Row>
        <Row label="Any user of the allowed tenants">
          <OnOff on={data.users.allowAnyTenantUser} />
        </Row>
        <Row label="Scope">{data.users.scope}</Row>
        <Row label="Create a Beacon user on first call">
          {data.users.autoProvision ? `Yes, as ${data.users.defaultRoleName}` : 'No'}
        </Row>
        <Row label="Projects for every user">
          <Values values={data.users.projectIds.map(projectLabel)} empty="None" />
        </Row>
        <Row label="Roles and memberships from mappings">{data.users.manageMembership}</Row>
      </Section>

      <Section title="Projects by app role or group">
        {data.users.groupProjects.length === 0 ? (
          <Empty>No app role or group gives projects.</Empty>
        ) : (
          data.users.groupProjects.map(x => (
            <Row key={x.key} label={<span className="mono">{x.key}</span>}>
              <Values values={x.projectIds.map(projectLabel)} empty="No projects" />
            </Row>
          ))
        )}
      </Section>

      <Section title="Access mappings">
        {data.users.accessMappings.length === 0 ? (
          <Empty>No app role or group gives a role or a project membership.</Empty>
        ) : (
          data.users.accessMappings.map(x => (
            <Row key={x.key} label={<span className="mono">{x.key}</span>}>
              <Values
                values={[
                  ...(x.globalRole ? [`Global role: ${x.globalRole}`] : []),
                  ...x.projects.map(y => `Project ${y.projectId}: ${y.role}`),
                ]}
                empty="Gives nothing"
              />
            </Row>
          ))
        )}
        {data.users.accessMappings.length > 0 && data.users.manageMembership === 'Off' && (
          <p className="m-0 text-xs text-text-muted">
            Not applied: <span className="mono">Users:ManageMembership</span> is Off.
          </p>
        )}
      </Section>

      <Section title="Host claims by app role or group">
        {data.users.hostClaimMappings.length === 0 ? (
          <Empty>No app role or group gives host claims.</Empty>
        ) : (
          data.users.hostClaimMappings.map(x => (
            <Row key={x.key} label={<span className="mono">{x.key}</span>}>
              <Values values={x.claimTypes} empty="No claims" />
            </Row>
          ))
        )}
        <p className="m-0 text-xs text-text-muted">Claim types only; the values are not shown.</p>
      </Section>

      <Section title="Systems">
        {data.systems.length === 0 ? (
          <Empty>No system caller is configured.</Empty>
        ) : (
          data.systems.map(x => (
            <Row key={x.name} label={x.name}>
              <Values
                values={[
                  x.clientId ? `Client id ${x.clientId}` : `Object id ${x.objectId ?? ''}`,
                  `Scope ${x.scope}`,
                  x.projectIds.length > 0 ? x.projectIds.map(projectLabel).join(', ') : 'No projects',
                  ...(x.hostClaimTypes.length > 0 ? [`Host claims: ${x.hostClaimTypes.join(', ')}`] : []),
                ]}
                empty=""
              />
            </Row>
          ))
        )}
      </Section>
    </div>
  );
}

function StateBanner({ data }: { data: McpCallerConfiguration }) {
  if (!data.inEffect) {
    return (
      <Banner
        tone="info"
        title="The host decides who may call MCP"
        sub="The host registered its own caller mapper, so the settings below decide nothing."
      />
    );
  }

  if (!data.bearerEnabled) {
    return <Banner tone="info" title="Bearer tokens are off" sub="No token caller reaches MCP; API keys still do." />;
  }

  if (!data.users.enabled && data.systems.length === 0) {
    return (
      <Banner
        tone="warn"
        title="No token caller is admitted"
        sub="User tokens are off and no system caller is configured, so every bearer token on MCP is refused."
      />
    );
  }

  if (data.allowedTenants.length === 0) {
    return (
      <Banner
        tone="warn"
        title="No tenant is allowed"
        sub="Every bearer token on MCP is refused until Beacon:Mcp:Callers:AllowedTenants lists its tenant."
      />
    );
  }

  return null;
}

function projectLabel(id: number): string {
  return `Project ${id}`;
}

function Section({ title, children }: { title: string; children: ReactNode }) {
  return (
    <section className="flex flex-col gap-2" aria-label={title}>
      <h3 className="m-0 text-sm font-semibold text-text">{title}</h3>
      {children}
    </section>
  );
}

function Row({ label, children }: { label: ReactNode; children: ReactNode }) {
  return (
    <div className="grid grid-cols-[minmax(0,16rem)_minmax(0,1fr)] gap-3 text-sm">
      <div className="text-text-muted break-words">{label}</div>
      <div className="text-text break-words">{children}</div>
    </div>
  );
}

function Empty({ children }: { children: ReactNode }) {
  return <p className="m-0 text-sm text-text-muted">{children}</p>;
}

function OnOff({ on }: { on: boolean }) {
  return <Pill tone={on ? 'ok' : 'neutral'}>{on ? 'On' : 'Off'}</Pill>;
}

function Values({ values, empty }: { values: string[]; empty: string }) {
  if (values.length === 0) {
    return <span className="text-text-muted">{empty}</span>;
  }

  return (
    <ul className="m-0 p-0 list-none flex flex-col gap-1">
      {values.map(x => (
        <li key={x} className="mono text-xs">
          {x}
        </li>
      ))}
    </ul>
  );
}
