---
paths:
  - "src/Beacon.Core/Configuration/{RegulatedProfile*,DeploymentProfileOptions,IRegulatedProfileBoundSettings,McpLockPolicy,McpDeploymentOptions,McpSetting*}.cs"
  - "src/Beacon.Core/Services/McpSettingsProvider.cs"
  - "src/Beacon.Core/Services/Security/**"
  - "src/Beacon.Core/Handlers/McpSettings/**"
  - "src/Beacon.Api/DeploymentProfileStartupReport.cs"
  - "src/Beacon.Tests/Unit/RowData/**"
---

# PII detection, deployment locks, regulated profile

> §1.6 in detail.
> The short core of every §1.x rule is in `security.md`, which is always loaded and still applies.

## §1.6 Locks and custom patterns

- MCP read-only enforcement and PII detection are pinned on by the deployment locks `Beacon:Mcp:ForceReadOnly` / `ForcePiiDetection` (default on, binding on Admins too; with `ForceReadOnly` the gate forces read-only whatever the request says), and every MCP settings change is recorded in `AppSettingHistory` (`McpSettingsChangeAudit`) — do not flip those defaults or skip the audit.
- A custom PII pattern that cannot be evaluated refuses the query (and marks a column as PII), never skips; a new pattern is at most 500 characters and must not use lookarounds, backreferences or atomic groups (`CustomPiiPattern`, linear-time engine).

## §1.6 Regulated profile

- `Beacon:Profile = Regulated` (`RegulatedProfile`, `DeploymentProfileOptions`;
  - unset or `None` changes nothing, any other value fails startup)
  - fills only the keys the host's configuration leaves unset (`RegulatedProfile.DefaultedKeys`: the MCP audit, row-data and ceiling keys, `Retention:Locked`, the two `Beacon:Audit` switches, the cookie's `SecureAlways`, a 12-character password minimum; a weaker value set in code for such a key is raised)
  - and never overrides a configured value: a setting weaker than the profile requires, or unset where the host must decide, fails startup, all listed in one message.
- The list lives in `RegulatedProfile.Assess` (`RegulatedProfileSettings`), grouped as the MCP locks and ceilings, retention, request limits and password guessing, sign-in and access, browser protections (judged on Beacon.Api's bound `BeaconHostSecurityOptions` through `IRegulatedProfileBoundSettings`), the approval workflow (code options; not judged in the MCP gateway, `McpGatewayDeployment`), audit and encryption, and data-source and LLM connections (`Beacon:DataSources:AllowedHosts` required);
  - `DeploymentProfileStartupReport` logs the same checks once (9130 Warning; without a profile only for `RegulatedProfile.OriginalSettings`, the rest one 9133 Information; 9131 Information and 9132 for the embed/migration surfaces that are on, under the profile), configuration names only.
- Never make the profile override a configured value, and add a new weak default to `RegulatedProfile.Assess`.
