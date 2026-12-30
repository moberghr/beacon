import type { ReactNode } from 'react';
import { Banner, Pill } from '@/components/beacon';
import { McpCallerGrantsEditor } from './McpCallerGrantsEditor';
import { useMcpCallerConfiguration, type McpCallerConfiguration } from './queries';

/**
 * Who may call MCP with a bearer token, as the deployment configured it (`Beacon:Mcp:Callers`). Read only: these
 * settings decide who is admitted at all, so only the host's configuration changes them. The project grants per app
 * role or group are the exception: {@link McpCallerGrantsEditor} lets an Admin add stored ones.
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
        can change who is admitted here, an Admin included; only the host&apos;s configuration can. An Admin can add
        project grants for app roles and groups below. A token that is refused is logged and recorded in the security
        audit trail as <span className="mono">auth.mcp_caller_refused</span> with its reason.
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
        {!data.oidc && (
          <Row label="Allowed tenants">
            <Values values={data.allowedTenants} empty="None: every token is refused" />
          </Row>
        )}
      </Section>

      {data.oidc && (
        <Section title="OpenID Connect provider">
          <Row label="Authority">
            <Values values={[data.oidc.authority]} empty="" />
          </Row>
          <Row label="Required scopes">
            <Values values={data.oidc.requiredScopes} empty="None: every token is refused" />
          </Row>
          <Row label="Allowed clients">
            {data.oidc.allowAnyClient ? (
              'Any client of the provider'
            ) : (
              <Values values={data.oidc.allowedClientIds} empty="None: every token is refused" />
            )}
          </Row>
          <Row label="Claim that identifies the person">
            <Values values={[data.oidc.subjectClaim]} empty="" />
          </Row>
          <Row label="Claim that lists roles">
            <Values values={data.oidc.rolesClaim ? [data.oidc.rolesClaim] : []} empty="None: no role is read" />
          </Row>
          <Row label="Claim that lists groups">
            <Values values={data.oidc.groupsClaim ? [data.oidc.groupsClaim] : []} empty="None: no group is read" />
          </Row>
        </Section>
      )}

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
        <Row label={data.oidc ? 'Any user of the provider' : 'Any user of the allowed tenants'}>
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

      <McpCallerGrantsEditor />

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

  if (!data.oidc && data.allowedTenants.length === 0) {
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
