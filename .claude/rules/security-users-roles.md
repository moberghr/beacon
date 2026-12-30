---
paths:
  - "src/Beacon.Core/Handlers/{Users,Recipients}/**"
  - "src/Beacon.Core/Services/{UserManagementService,RoleService,RecipientService}*.cs"
  - "src/Beacon.Core/Authorization/{*BeaconPermission,ReviewerAuthority}*.cs"
  - "src/Beacon.Core/ChangeApprovals/**"
  - "src/Beacon.Api/Authentication/BeaconPermission*.cs"
---

# Users, functional roles and the Admin grant

> §1.13 in detail — functional permissions, who sees recipients, sign-in control, approval kind 6.
> The short core of every §1.x rule is in `security.md`, which is always loaded and still applies.

## §1.13 Functional permissions and recipients

- The Admin role's duties are split into `BeaconPermissions` (`Approver`, `Auditor`, `SecurityAdmin`, `UserAdmin`, `DataSourceAdmin`, `MigrationOperator`). An Admin holds all of them; anyone else holds one through its functional role (a level-0 system role named by `Beacon:Authorization:Roles`, seeded by `SystemRoleSeeder` after migration in `UseBeacon` and the standalone migrators, and again where roles are used, assigned only by an Admin) or, when configured, an identity-provider app role mapped at sign-in (`Beacon:Authorization:IdpRoles`).
- Routes declare `RequireBeaconPermission` / `AdmitBeaconPermission`; `BeaconPermissionEndpointFilter` re-checks the live permissions through `IBeaconPermissionAccessor`.
- Functional permissions (`BeaconPermissions`: Approver, Auditor, SecurityAdmin, UserAdmin, DataSourceAdmin, MigrationOperator) grant no project data: the evaluator's bypass stays bound to Admin, a duty's grant goes through `ProjectCheck.GrantedBy` or its handler (read live through `IBeaconPermissionAccessor`), and an API key never holds one.
- By design an Approver reads every query approval and change request it may decide, the proposed SQL and names included, in every project and without a membership (kinds 5 and 6: a live Admin only).
- Recipients are project-less: every reader lists them by name, type and description to attach them, and only those who change recipients (SecurityAdmin, Admin) see their destinations and headers, masked, and their body templates.

## §1.13 Sign-in control

- Only an Admin controls how an account signs in (creating password accounts, changing user names, e-mails or external ids); a UserAdmin cannot.

## §1.13 The Admin role needs approval (kind 6)

- Under `ApprovalWorkflow.CoversAdminRoleGrants` (kind 6, `AdminRoleGrantApproval`) no path grants the Admin role unreviewed: `SetUserRolesHandler` and `UserManagementService.CreateInternalUserAsync`/`CreateExternalUserAsync` apply the rest of the save and submit the grant (ids and the role name only; one transaction that takes the user's row, or saves the new user first), a requester Beacon cannot name is refused (403);
  - JIT provisioning (`GetOrCreateExternalUserAsync`) whose default role is Admin provisions no role (Warning), the obsolete `AssignRoleAsync` refuses it, first-run setup still makes the super admin an Admin;
  - IdP app roles map onto functional permissions only.
- Kind 6 is read and decided only by a live Admin (`Readable()`, `KindRefusal`) and never by its requester, whatever `AllowSelfApproval` says;
  - the request's definition hash binds the user's security stamp at submission (never stored in clear): a user name, e-mail, enabled or password-reset change supersedes it in the same save (requester notified after commit), any other new stamp makes it stale (409), re-granting supersedes the outdated one;
  - approval applies while the user exists, is not archived, holds no Admin role and still holds that stamp, adds the role (assigned by the requester), renews the security stamp and stages `RolesChanged`.
- Removing Admin and functional roles stay immediate.
