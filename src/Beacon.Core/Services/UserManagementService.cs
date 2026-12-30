using System.Data;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Beacon.Core.Authentication;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Helpers;
using Beacon.Core.Models;
using Beacon.Core.Models.UserManagement;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Services.Security;

namespace Beacon.Core.Services;

internal class UserManagementService(
    IDbContextFactory<BeaconContext> contextFactory,
    IPasswordHasher passwordHasher,
    IRoleService roleService,
    BeaconConfiguration configuration,
    TimeProvider timeProvider,
    ISecurityAuditRecorder securityAudit,
    ILogger<UserManagementService>? logger = null,
    SessionStampExpectation? stampExpectation = null,
    IOptions<RateLimitOptions>? rateLimits = null,
    ChangeApprovals.AdminRoleGrantApproval? adminRoleGrants = null) : IUserManagementService
{
    private const string InvalidCredentials = "Invalid username or password.";
    private const string CurrentPasswordIncorrect = "Current password is incorrect.";
    private const string NewPasswordMustDiffer = "The new password must differ from the current one.";
    private const string NewPasswordRequired = "Your password was set by an administrator. Choose a new password to finish signing in.";

    private const string AdminGrantNotReviewable =
        "The Admin role cannot be granted here while the approval workflow reviews its grants: set the user's roles, which submits the grant for approval.";

    // A well-formed credential no password matches: verifying against it costs what a real verification costs.
    private static readonly string DummyPasswordHash = PasswordHasher.UnmatchableHash();
    private static readonly string DummyPasswordSalt = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    // "No super admin has EVER existed": an archived super admin counts, so archiving it never reopens first-run setup,
    // and users created by any other path (SSO, MCP, an administrator) never close it. A host that owns sign-in has no
    // first run at all.
    public async Task<bool> IsFirstRunAsync(CancellationToken ct = default)
    {
        if (configuration.UserManagement.HostOwnsSignIn)
        {
            return false;
        }

        await using var context = await contextFactory.CreateDbContextAsync(ct);

        return !await context.Users
            .IgnoreQueryFilters()
            .Where(x => x.IsSuperAdmin)
            .AnyAsync(ct);
    }

    public async Task<BeaconUserData> CreateSuperAdminAsync(CreateSuperAdminRequest request, CancellationToken ct = default)
    {
        var userName = UserAccountFields.Trimmed(request.UserName);
        var email = UserAccountFields.TrimmedEmail(request.Email);
        if (UserAccountFields.Problem(userName, email) is { } invalidAccount)
        {
            throw new BeaconException(invalidAccount);
        }

        ValidatePassword(request.Password);
        if (!string.Equals(request.Password, request.ConfirmPassword, StringComparison.Ordinal))
        {
            throw new BeaconException("Passwords do not match.");
        }

        // Seeded on its own connection before the transaction below, so the serializable unit stays
        // read-super-admins-then-insert. Two concurrent first-run requests may both try to seed: the loser's unique
        // violation is harmless, and the Admin role lookup inside the transaction proves the roles exist.
        try
        {
            await roleService.SeedSystemRolesAsync(ct);
        }
        catch (DbUpdateException ex) when (DbUniqueViolation.IsUniqueViolation(ex))
        {
            // A concurrent request seeded the roles first; nothing is lost.
        }

        var (hash, salt) = passwordHasher.HashPassword(request.Password);

        await using var context = await contextFactory.CreateDbContextAsync(ct);

        // Through the execution strategy, so a host that enables retry-on-failure gets a retried unit instead of an
        // "execution strategy does not support user-initiated transactions" error. A retry starts from a clean tracker
        // and re-reads: after a concurrent setup committed, it refuses below.
        var strategy = context.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
        {
            context.ChangeTracker.Clear();

            // Serializable makes "no super admin has ever existed → insert" atomic on both providers without
            // provider-specific SQL: PostgreSQL's SSI aborts one of two concurrent attempts with a serialization
            // failure, and SQL Server's key-range locks make them deadlock so one is chosen as the victim. Either way
            // exactly one first-run insert commits.
            await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);

            var superAdminEverExisted = await context.Users
                .IgnoreQueryFilters()
                .Where(x => x.IsSuperAdmin)
                .AnyAsync(ct);
            if (superAdminEverExisted)
            {
                throw new BeaconException("Super admin already exists. Setup has already been completed.");
            }

            var adminRole = await context.Roles
                .Where(x => x.Name == RoleService.RoleNames.Admin)
                .FirstAsync(ct);

            // EF fixes up the join-table FK on SaveChanges, so the user row and its Admin role assignment commit
            // together (§5.7 — one SaveChangesAsync per unit of work). No assigner is recorded: first-run setup grants the
            // Admin role, through the setup token, to the account it creates.
            var user = new BeaconUser
            {
                ExternalId = Guid.NewGuid().ToString(),
                UserName = userName,
                Email = email,
                DisplayName = request.DisplayName ?? userName,
                IsInternalUser = true,
                PasswordHash = hash,
                PasswordSalt = salt,
                IsSuperAdmin = true,
                IsEnabled = true,
                UserRoles = new List<BeaconUserRole>
                {
                    new()
                    {
                        RoleId = adminRole.Id,
                        AssignedAt = DateTime.UtcNow,
                    },
                },
            };

            // Created with the setup token, by nobody signed in.
            context.Users.Add(user);
            await securityAudit.SaveWithEventsAsync(
                context,
                () =>
                [
                    new SecurityAuditEntry(SecurityAuditActions.SuperAdminCreated)
                        .On(SecurityAuditResources.User, user.Id)
                        .By(SecurityAuditActor.Anonymous)
                        .With(new SecurityAuditDetails().Add("roleIds", [adminRole.Id]))
                ],
                ct);
            await transaction.CommitAsync(ct);

            return new BeaconUserData
            {
                Id = user.Id,
                ExternalId = user.ExternalId,
                UserName = user.UserName,
                Email = user.Email,
                DisplayName = user.DisplayName,
                IsInternalUser = user.IsInternalUser,
                IsSuperAdmin = user.IsSuperAdmin,
                IsEnabled = user.IsEnabled,
                CreatedTime = user.CreatedTime,
                Roles = new List<BeaconRoleData>
                {
                    new()
                    {
                        Id = adminRole.Id,
                        Name = adminRole.Name,
                        Description = adminRole.Description,
                        IsSystemRole = adminRole.IsSystemRole,
                        Level = adminRole.Level
                    }
                }
            };
        });
    }

    public async Task<List<BeaconUserData>> GetUsersAsync(string? search = null, CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);

        var query = context.Users.AsQueryable();

        if (!string.IsNullOrWhiteSpace(search))
        {
            query = query.Where(u =>
                u.UserName.Contains(search) ||
                (u.Email != null && u.Email.Contains(search)) ||
                (u.DisplayName != null && u.DisplayName.Contains(search)));
        }

        return await query
            .OrderBy(u => u.UserName)
            .Select(u => new BeaconUserData
            {
                Id = u.Id,
                ExternalId = u.ExternalId,
                IdentityProvider = u.IdentityProvider,
                UserName = u.UserName,
                Email = u.Email,
                DisplayName = u.DisplayName,
                IsInternalUser = u.IsInternalUser,
                IsSuperAdmin = u.IsSuperAdmin,
                IsEnabled = u.IsEnabled,
                LastLoginAt = u.LastLoginAt,
                CreatedTime = u.CreatedTime,
                Roles = u.UserRoles.Select(ur => new BeaconRoleData
                {
                    Id = ur.Role.Id,
                    Name = ur.Role.Name,
                    Description = ur.Role.Description,
                    IsSystemRole = ur.Role.IsSystemRole,
                    Level = ur.Role.Level
                }).ToList()
            })
            .ToListAsync(ct);
    }

    public async Task<BeaconUserData?> GetUserByIdAsync(int userId, CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);

        return await context.Users
            .Where(u => u.Id == userId)
            .Select(u => new BeaconUserData
            {
                Id = u.Id,
                ExternalId = u.ExternalId,
                IdentityProvider = u.IdentityProvider,
                UserName = u.UserName,
                Email = u.Email,
                DisplayName = u.DisplayName,
                IsInternalUser = u.IsInternalUser,
                IsSuperAdmin = u.IsSuperAdmin,
                IsEnabled = u.IsEnabled,
                LastLoginAt = u.LastLoginAt,
                CreatedTime = u.CreatedTime,
                Roles = u.UserRoles.Select(ur => new BeaconRoleData
                {
                    Id = ur.Role.Id,
                    Name = ur.Role.Name,
                    Description = ur.Role.Description,
                    IsSystemRole = ur.Role.IsSystemRole,
                    Level = ur.Role.Level
                }).ToList()
            })
            .FirstOrDefaultAsync(ct);
    }

    public async Task<BeaconUserData?> GetUserByExternalIdAsync(string externalId, CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);

        return await context.Users
            .Where(u => u.ExternalId == externalId)
            .Select(u => new BeaconUserData
            {
                Id = u.Id,
                ExternalId = u.ExternalId,
                IdentityProvider = u.IdentityProvider,
                UserName = u.UserName,
                Email = u.Email,
                DisplayName = u.DisplayName,
                IsInternalUser = u.IsInternalUser,
                IsSuperAdmin = u.IsSuperAdmin,
                IsEnabled = u.IsEnabled,
                LastLoginAt = u.LastLoginAt,
                CreatedTime = u.CreatedTime,
                ApiKeyGeneration = u.ApiKeyGeneration,
                Roles = u.UserRoles.Select(ur => new BeaconRoleData
                {
                    Id = ur.Role.Id,
                    Name = ur.Role.Name,
                    Description = ur.Role.Description,
                    IsSystemRole = ur.Role.IsSystemRole,
                    Level = ur.Role.Level
                }).ToList()
            })
            .FirstOrDefaultAsync(ct);
    }

    public async Task<BeaconUserData?> GetUserByExternalIdAndProviderAsync(string externalId, string? identityProvider, CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);

        return await context.Users
            .Where(x => x.ExternalId == externalId)
            .Where(x => x.IdentityProvider == identityProvider)
            .Select(x =>
                new BeaconUserData
                {
                    Id = x.Id,
                    ExternalId = x.ExternalId,
                    IdentityProvider = x.IdentityProvider,
                    UserName = x.UserName,
                    Email = x.Email,
                    DisplayName = x.DisplayName,
                    IsInternalUser = x.IsInternalUser,
                    IsSuperAdmin = x.IsSuperAdmin,
                    IsEnabled = x.IsEnabled,
                    LastLoginAt = x.LastLoginAt,
                    CreatedTime = x.CreatedTime,
                    Roles = x.UserRoles.Select(y =>
                        new BeaconRoleData
                        {
                            Id = y.Role.Id,
                            Name = y.Role.Name,
                            Description = y.Role.Description,
                            IsSystemRole = y.Role.IsSystemRole,
                            Level = y.Role.Level
                        }).ToList()
                })
            .FirstOrDefaultAsync(ct);
    }

    public async Task<List<BearerUserCandidate>> GetBearerUserCandidatesAsync(
        string externalId,
        string identityProvider,
        bool includeWithoutIdentityProvider,
        CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);

        // Archived rows included (flagged): the binding refuses an archived match instead of overlooking it.
        return await context.Users
            .IgnoreQueryFilters()
            .Where(x => !x.IsInternalUser)
            .Where(x => !x.IsSuperAdmin)
            .Where(x => x.ExternalId == externalId)
            .Where(x => x.IdentityProvider == identityProvider
                || (includeWithoutIdentityProvider && x.IdentityProvider == null))
            .OrderBy(x => x.Id)
            .Select(x =>
                new BearerUserCandidate
                {
                    IsArchived = x.ArchivedTime != null,
                    User = new BeaconUserData
                    {
                        Id = x.Id,
                        ExternalId = x.ExternalId,
                        IdentityProvider = x.IdentityProvider,
                        UserName = x.UserName,
                        Email = x.Email,
                        DisplayName = x.DisplayName,
                        IsInternalUser = x.IsInternalUser,
                        IsSuperAdmin = x.IsSuperAdmin,
                        IsEnabled = x.IsEnabled,
                        LastLoginAt = x.LastLoginAt,
                        CreatedTime = x.CreatedTime,
                        TokensValidAfter = x.TokensValidAfter,
                        Roles = x.UserRoles.Select(y =>
                            new BeaconRoleData
                            {
                                Id = y.Role.Id,
                                Name = y.Role.Name,
                                Description = y.Role.Description,
                                IsSystemRole = y.Role.IsSystemRole,
                                Level = y.Role.Level
                            }).ToList()
                    }
                })
            .ToListAsync(ct);
    }

    public async Task<BeaconUserData?> GetUserByUserNameAsync(string userName, CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);

        return await context.Users
            .Where(u => u.UserName == userName)
            .Select(u => new BeaconUserData
            {
                Id = u.Id,
                ExternalId = u.ExternalId,
                IdentityProvider = u.IdentityProvider,
                UserName = u.UserName,
                Email = u.Email,
                DisplayName = u.DisplayName,
                IsInternalUser = u.IsInternalUser,
                IsSuperAdmin = u.IsSuperAdmin,
                IsEnabled = u.IsEnabled,
                LastLoginAt = u.LastLoginAt,
                CreatedTime = u.CreatedTime,
                Roles = u.UserRoles.Select(ur => new BeaconRoleData
                {
                    Id = ur.Role.Id,
                    Name = ur.Role.Name,
                    Description = ur.Role.Description,
                    IsSystemRole = ur.Role.IsSystemRole,
                    Level = ur.Role.Level
                }).ToList()
            })
            .FirstOrDefaultAsync(ct);
    }

    public async Task<BaseResponse> CreateInternalUserAsync(CreateInternalUserRequest request, CancellationToken ct = default)
    {
        if (!configuration.UserManagement.AllowInternalUsers)
        {
            return new BaseResponse { Success = false, Message = "Internal user creation is disabled." };
        }

        if (UserAccountFields.Problem(request.UserName, request.Email) is { } invalidAccount)
        {
            return new BaseResponse { Success = false, Message = invalidAccount };
        }

        await using var context = await contextFactory.CreateDbContextAsync(ct);

        // Check for duplicate username
        if (await context.Users.AnyAsync(u => u.UserName == request.UserName, ct))
        {
            return new BaseResponse { Success = false, Message = "A user with this username already exists." };
        }

        // Validate password
        try
        {
            ValidatePassword(request.Password);
        }
        catch (BeaconException ex)
        {
            return new BaseResponse { Success = false, Message = ex.Message };
        }

        var (hash, salt) = passwordHasher.HashPassword(request.Password);

        // Filter the requested roles to those that actually exist before staging,
        // so the user + UserRoles commit together in a single SaveChanges (§5.7).
        var validRoles = await NewUserRolesAsync(context, request.RoleIds, ct);
        var adminGrant = GovernedAdminGrant(validRoles);
        if (adminGrant != null && adminRoleGrants == null)
        {
            return new BaseResponse { Success = false, Message = AdminGrantNotReviewable };
        }

        var requester = adminGrant == null ? null : await adminRoleGrants!.RequesterAsync(null, ct);
        var validRoleIds = validRoles
            .Where(x => x.Id != adminGrant)
            .Select(x => x.Id)
            .ToList();

        var externalId = Guid.NewGuid().ToString();
        BeaconUser NewUser() => new()
        {
            ExternalId = externalId,
            UserName = request.UserName,
            Email = request.Email,
            DisplayName = request.DisplayName ?? request.UserName,
            IsInternalUser = true,
            PasswordHash = hash,
            PasswordSalt = salt,
            IsSuperAdmin = false,
            IsEnabled = true,

            // The administrator chose this password: the user replaces it at their first sign-in.
            MustChangePassword = true,
            UserRoles = validRoleIds
                .Select(roleId => new BeaconUserRole
                {
                    RoleId = roleId,
                    AssignedByUserId = request.AssignedByUserId,
                    AssignedAt = DateTime.UtcNow,
                })
                .ToList(),
        };

        if (requester != null)
        {
            await CreateWithAdminGrantAsync(context, NewUser, true, validRoleIds, requester, adminGrant!.Value, ct);

            return new BaseResponse { Success = true, Message = "User created successfully. " + ChangeApprovals.AdminRoleGrantApproval.GrantWaitsMessage };
        }

        var user = NewUser();
        context.Users.Add(user);
        await securityAudit.SaveWithEventsAsync(context, () => [UserCreated(user.Id, true, validRoleIds)], ct);

        return new BaseResponse { Success = true, Message = "User created successfully." };
    }

    public async Task<BeaconUserData> GetOrCreateExternalUserAsync(
        string externalId,
        string identityProvider,
        string userName,
        string? email,
        string? displayName,
        string? defaultRoleName,
        CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);

        var existing = await SignInExistingExternalUserAsync(context, externalId, identityProvider, ct);
        if (existing != null)
        {
            return existing;
        }

        // Nobody is provisioned before first-run setup: the first user of an installation is always the super admin
        // created with the setup token, never whoever reaches SSO or MCP first. A host that owns sign-in has already
        // decided who this is, and has no setup to wait for.
        var setupCompleted = configuration.UserManagement.HostOwnsSignIn
            || await context.Users
                .IgnoreQueryFilters()
                .Where(x => x.IsSuperAdmin)
                .AnyAsync(ct);
        if (!setupCompleted)
        {
            throw new BeaconException(
                "First-run setup has not been completed: users are provisioned only after the super admin exists.");
        }

        // A concurrent sign-in or request may seed the roles first; the unique violation is harmless, and the default
        // role is looked up below.
        try
        {
            await roleService.SeedSystemRolesAsync(ct);
        }
        catch (DbUpdateException ex) when (DbUniqueViolation.IsUniqueViolation(ex))
        {
            // Seeded concurrently; nothing is lost.
        }

        // No default role configured: the user is provisioned with no role and has no permissions until an admin
        // assigns one.
        BeaconRole? defaultRole = null;
        if (!string.IsNullOrWhiteSpace(defaultRoleName))
        {
            defaultRole = await context.Roles
                .Where(x => x.Name == defaultRoleName)
                .FirstOrDefaultAsync(ct)
                ?? throw new BeaconException($"Default role '{defaultRoleName}' does not exist.");
        }

        // While the workflow reviews grants of the Admin role, nobody gets it by signing in: the user is provisioned with no
        // role, never with one nobody approved.
        if (defaultRole != null
            && ChangeApprovals.AdminRoleGrantApproval.IsAdminRole(defaultRole.Name)
            && configuration.ApprovalWorkflow.Covers(Data.Enums.ChangeApprovalKind.AdminRoleGrant))
        {
            logger?.LogWarning(
                "A user provisioned at a first sign-in is given no role: the default role is the Admin role, whose grants the approval workflow reviews ({Option}). Configure a default role that is not Admin",
                nameof(BeaconConfiguration.ApprovalWorkflow) + "." + nameof(ApprovalWorkflowOptions.CoversAdminRoleGrants));
            defaultRole = null;
        }

        // Stage the default role on the navigation collection so the user and
        // the UserRole commit together in a single SaveChanges (§5.7). No assigner is recorded: Beacon grants the configured
        // default role itself, at the user's first sign-in, not a person.
        var newUser = new BeaconUser
        {
            ExternalId = externalId,
            IdentityProvider = identityProvider,
            UserName = userName,
            Email = email,
            DisplayName = displayName ?? userName,
            IsInternalUser = false,
            IsSuperAdmin = false,
            IsEnabled = true,
            LastLoginAt = DateTime.UtcNow,
            UserRoles = defaultRole == null
                ? new List<BeaconUserRole>()
                : new List<BeaconUserRole>
                {
                    new()
                    {
                        RoleId = defaultRole.Id,
                        AssignedAt = DateTime.UtcNow,
                    }
                },
        };

        // Provisioned by Beacon itself at the subject's first sign-in (SSO or a mapped MCP caller), with the configured
        // default role. The actor is named here: the request's caller is not resolved yet while it signs in.
        context.Users.Add(newUser);
        try
        {
            await securityAudit.SaveWithEventsAsync(
                context,
                () =>
                [
                    new SecurityAuditEntry(SecurityAuditActions.UserProvisioned)
                        .On(SecurityAuditResources.User, newUser.Id)
                        .By(SecurityAuditActor.System)
                        .With(new SecurityAuditDetails().Add("roleIds", defaultRole == null ? [] : [defaultRole.Id]))
                ],
                ct);
        }
        catch (DbUpdateException ex) when (DbUniqueViolation.IsUniqueViolation(ex))
        {
            // A parallel first sign-in of the same subject created the user first: it is read on a fresh context (this
            // one's transaction is aborted on PostgreSQL) through the same lookup, archived and disabled refusals included.
            // Not found, another account holds the user name, or the subject's id under another identity provider; which
            // index refused is not told, and the refusal names no value.
            await using var fresh = await contextFactory.CreateDbContextAsync(ct);

            return await SignInExistingExternalUserAsync(fresh, externalId, identityProvider, ct)
                ?? throw new BeaconException("This account could not be created: it conflicts with an existing account.");
        }

        return new BeaconUserData
        {
            Id = newUser.Id,
            ExternalId = newUser.ExternalId,
            IdentityProvider = newUser.IdentityProvider,
            UserName = newUser.UserName,
            Email = newUser.Email,
            DisplayName = newUser.DisplayName,
            IsInternalUser = newUser.IsInternalUser,
            IsSuperAdmin = newUser.IsSuperAdmin,
            IsEnabled = newUser.IsEnabled,
            LastLoginAt = newUser.LastLoginAt,
            CreatedTime = newUser.CreatedTime,
            Roles = defaultRole == null
                ? new List<BeaconRoleData>()
                : new List<BeaconRoleData>
                {
                    new()
                    {
                        Id = defaultRole.Id,
                        Name = defaultRole.Name,
                        Description = defaultRole.Description,
                        IsSystemRole = defaultRole.IsSystemRole,
                        Level = defaultRole.Level
                    }
                }
        };
    }

    public async Task<BaseResponse> CreateExternalUserAsync(CreateExternalUserRequest request, CancellationToken ct = default)
    {
        if (UserAccountFields.Problem(request.UserName, request.Email) is { } invalidAccount)
        {
            return new BaseResponse { Success = false, Message = invalidAccount };
        }

        await using var context = await contextFactory.CreateDbContextAsync(ct);

        // Check for duplicate external ID
        if (await context.Users.AnyAsync(u => u.ExternalId == request.ExternalId, ct))
        {
            return new BaseResponse { Success = false, Message = "A user with this external ID already exists." };
        }

        // Check for duplicate username
        if (await context.Users.AnyAsync(u => u.UserName == request.UserName, ct))
        {
            return new BaseResponse { Success = false, Message = "A user with this username already exists." };
        }

        // Filter the requested roles to those that actually exist before staging,
        // so the user + UserRoles commit together in a single SaveChanges (§5.7).
        var validRoles = await NewUserRolesAsync(context, request.RoleIds, ct);
        var adminGrant = GovernedAdminGrant(validRoles);
        if (adminGrant != null && adminRoleGrants == null)
        {
            return new BaseResponse { Success = false, Message = AdminGrantNotReviewable };
        }

        var requester = adminGrant == null ? null : await adminRoleGrants!.RequesterAsync(null, ct);
        var validRoleIds = validRoles
            .Where(x => x.Id != adminGrant)
            .Select(x => x.Id)
            .ToList();

        BeaconUser NewUser() => new()
        {
            ExternalId = request.ExternalId,
            UserName = request.UserName,
            Email = request.Email,
            DisplayName = request.DisplayName ?? request.UserName,
            IsInternalUser = false,
            IsSuperAdmin = false,
            IsEnabled = true,
            UserRoles = validRoleIds
                .Select(roleId => new BeaconUserRole
                {
                    RoleId = roleId,
                    AssignedByUserId = request.AssignedByUserId,
                    AssignedAt = DateTime.UtcNow,
                })
                .ToList(),
        };

        if (requester != null)
        {
            await CreateWithAdminGrantAsync(context, NewUser, false, validRoleIds, requester, adminGrant!.Value, ct);

            return new BaseResponse { Success = true, Message = "External user pre-registered successfully. " + ChangeApprovals.AdminRoleGrantApproval.GrantWaitsMessage };
        }

        var user = NewUser();
        context.Users.Add(user);
        await securityAudit.SaveWithEventsAsync(context, () => [UserCreated(user.Id, false, validRoleIds)], ct);

        return new BaseResponse { Success = true, Message = "External user pre-registered successfully." };
    }

    public async Task<BaseResponse> UpdateUserAsync(UpdateUserRequest request, CancellationToken ct = default)
    {
        return await InLastSuperAdminTransactionAsync(async context =>
        {
            var user = await context.Users.FindAsync(new object[] { request.UserId }, ct);
            if (user == null)
            {
                return new GuardedChange(new BaseResponse { Success = false, Message = "User not found." });
            }

            // Only what changes: an account stored before these rules can be saved again as it is.
            var invalidAccount = (user.UserName != request.UserName ? UserAccountFields.UserNameProblem(request.UserName) : null)
                ?? (EmptyAsNull(user.Email) != EmptyAsNull(request.Email) ? UserAccountFields.EmailProblem(request.Email) : null);
            if (invalidAccount != null)
            {
                return new GuardedChange(new BaseResponse { Success = false, Message = invalidAccount });
            }

            // Check for duplicate username (if changed)
            if (user.UserName != request.UserName &&
                await context.Users
                    .Where(x => x.UserName == request.UserName)
                    .Where(x => x.Id != request.UserId)
                    .AnyAsync(ct))
            {
                return new GuardedChange(new BaseResponse { Success = false, Message = "A user with this username already exists." });
            }

            if (user.IsSuperAdmin && user.IsEnabled && !request.IsEnabled && await IsLastEnabledSuperAdminAsync(context, ct))
            {
                return RefusedLastSuperAdmin(user.Id, "Cannot disable the last super admin.", "disable");
            }

            var wasEnabled = user.IsEnabled;

            // What the user signs in with, or whether they may: a change signs out every session they hold.
            var userNameChanged = user.UserName != request.UserName;
            var emailChanged = !string.Equals(EmptyAsNull(user.Email), EmptyAsNull(request.Email), StringComparison.Ordinal);
            var displayNameChanged = !string.Equals(user.DisplayName, request.DisplayName, StringComparison.Ordinal);
            var signsOut = user.IsEnabled != request.IsEnabled || userNameChanged || emailChanged;

            user.UserName = request.UserName;
            user.Email = request.Email;
            user.DisplayName = request.DisplayName;
            user.IsEnabled = request.IsEnabled;
            if (wasEnabled != user.IsEnabled)
            {
                // A person decided now: the host user resolver no longer enables the user again.
                user.HostDisabledTime = null;
            }

            var revokedKeys = !wasEnabled || !user.IsEnabled
                ? await RevokeApiKeysAsync(context, user, ct)
                : 0;

            // A pending grant of the Admin role was reviewed against how the user signed in: it can no longer be approved.
            ChangeApprovals.ChangeSubmission? superseded = null;
            if (signsOut)
            {
                user.SecurityStamp = SecurityStamps.New();
                superseded = await SupersedeAdminGrantsAsync(context, user.Id, ct);
            }

            // Which fields changed, never their values.
            if (signsOut || displayNameChanged || revokedKeys > 0)
            {
                await securityAudit.StageAsync(
                    context,
                    new SecurityAuditEntry(SecurityAuditActions.UserUpdated)
                        .On(SecurityAuditResources.User, user.Id)
                        .With(new SecurityAuditDetails()
                            .Add("userNameChanged", userNameChanged)
                            .Add("emailChanged", emailChanged)
                            .Add("displayNameChanged", displayNameChanged)
                            .Add("enabledBefore", wasEnabled)
                            .Add("enabledAfter", user.IsEnabled)
                            .Add("sessionsSignedOut", signsOut)
                            .Add("apiKeysRevoked", revokedKeys)),
                    ct);
            }

            await context.SaveChangesAsync(ct);

            return new GuardedChange(new BaseResponse { Success = true, Message = "User updated successfully." }, Superseded: superseded);
        }, ct);
    }

    public async Task<BaseResponse> DeleteUserAsync(int userId, CancellationToken ct = default)
    {
        return await InLastSuperAdminTransactionAsync(async context =>
        {
            var user = await context.Users.FindAsync(new object[] { userId }, ct);
            if (user == null)
            {
                return new GuardedChange(new BaseResponse { Success = false, Message = "User not found." });
            }

            if (user.IsSuperAdmin)
            {
                // Check if this is the last super admin
                var superAdminCount = await context.Users
                    .Where(x => x.IsSuperAdmin)
                    .CountAsync(ct);
                if (superAdminCount <= 1 || (user.IsEnabled && await IsLastEnabledSuperAdminAsync(context, ct)))
                {
                    return RefusedLastSuperAdmin(user.Id, "Cannot delete the last super admin.", "archive");
                }
            }

            user.Archive();
            user.SecurityStamp = SecurityStamps.New();
            var revokedKeys = await RevokeApiKeysAsync(context, user, ct);
            await securityAudit.StageAsync(
                context,
                new SecurityAuditEntry(SecurityAuditActions.UserArchived)
                    .On(SecurityAuditResources.User, user.Id)
                    .With(new SecurityAuditDetails().Add("apiKeysRevoked", revokedKeys)),
                ct);
            await context.SaveChangesAsync(ct);

            return new GuardedChange(new BaseResponse { Success = true, Message = "User deleted successfully." });
        }, ct);
    }

    public async Task<BaseResponse> ToggleUserEnabledAsync(int userId, CancellationToken ct = default)
    {
        return await InLastSuperAdminTransactionAsync(async context =>
        {
            var user = await context.Users.FindAsync(new object[] { userId }, ct);
            if (user == null)
            {
                return new GuardedChange(new BaseResponse { Success = false, Message = "User not found." });
            }

            if (user.IsSuperAdmin && user.IsEnabled && await IsLastEnabledSuperAdminAsync(context, ct))
            {
                return RefusedLastSuperAdmin(user.Id, "Cannot disable the last super admin.", "disable");
            }

            // Either transition revokes: disabling, and re-enabling too (see RevokeApiKeysAsync), and signs out every session.
            // A person decided it: the host user resolver no longer enables the user again.
            user.IsEnabled = !user.IsEnabled;
            user.HostDisabledTime = null;
            user.SecurityStamp = SecurityStamps.New();
            var superseded = await SupersedeAdminGrantsAsync(context, user.Id, ct);
            var revokedKeys = await RevokeApiKeysAsync(context, user, ct);
            await securityAudit.StageAsync(
                context,
                new SecurityAuditEntry(user.IsEnabled ? SecurityAuditActions.UserEnabled : SecurityAuditActions.UserDisabled)
                    .On(SecurityAuditResources.User, user.Id)
                    .With(new SecurityAuditDetails().Add("apiKeysRevoked", revokedKeys)),
                ct);

            await context.SaveChangesAsync(ct);

            return new GuardedChange(
                new BaseResponse
                {
                    Success = true,
                    Message = user.IsEnabled ? "User enabled successfully." : "User disabled successfully."
                },
                Superseded: superseded);
        }, ct);
    }

    public async Task<BaseResponse> AssignRoleAsync(int userId, int roleId, string? assignedBy, CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);

        var user = await context.Users.FindAsync(new object[] { userId }, ct);
        if (user == null)
        {
            return new BaseResponse { Success = false, Message = "User not found." };
        }

        var role = await context.Roles.FindAsync(new object[] { roleId }, ct);
        if (role == null)
        {
            return new BaseResponse { Success = false, Message = "Role not found." };
        }

        // Never granted unreviewed: while the workflow reviews grants of the Admin role, this path grants it to nobody.
        if (ChangeApprovals.AdminRoleGrantApproval.IsAdminRole(role.Name)
            && configuration.ApprovalWorkflow.Covers(Data.Enums.ChangeApprovalKind.AdminRoleGrant))
        {
            return new BaseResponse { Success = false, Message = AdminGrantNotReviewable };
        }

        // Check if already assigned
        if (await context.UserRoles.AnyAsync(ur => ur.UserId == userId && ur.RoleId == roleId, ct))
        {
            return new BaseResponse { Success = false, Message = "User already has this role." };
        }

        // A role change signs out every session the user holds.
        user.SecurityStamp = SecurityStamps.New();
        await securityAudit.StageAsync(context, RolesChanged(userId, [roleId], []), ct);
        context.UserRoles.Add(new BeaconUserRole
        {
            UserId = userId,
            RoleId = roleId,
            AssignedByUserId = assignedBy,
            AssignedAt = DateTime.UtcNow
        });

        await context.SaveChangesAsync(ct);

        return new BaseResponse { Success = true, Message = $"Role '{role.Name}' assigned successfully." };
    }

    public async Task<BaseResponse> RemoveRoleAsync(int userId, int roleId, CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);

        var userRole = await context.UserRoles
            .FirstOrDefaultAsync(ur => ur.UserId == userId && ur.RoleId == roleId, ct);

        if (userRole == null)
        {
            return new BaseResponse { Success = false, Message = "User does not have this role." };
        }

        // A role change signs out every session the user holds.
        var user = await context.Users
            .Where(x => x.Id == userId)
            .FirstOrDefaultAsync(ct);
        if (user != null)
        {
            user.SecurityStamp = SecurityStamps.New();
        }

        await securityAudit.StageAsync(context, RolesChanged(userId, [], [roleId]), ct);
        context.UserRoles.Remove(userRole);
        await context.SaveChangesAsync(ct);

        return new BaseResponse { Success = true, Message = "Role removed successfully." };
    }

    public async Task<BaseResponse> ChangePasswordAsync(int userId, string currentPassword, string newPassword, CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);

        var user = await context.Users.FindAsync(new object[] { userId }, ct);
        if (user == null)
        {
            return new BaseResponse { Success = false, Message = "User not found." };
        }

        if (!user.IsInternalUser)
        {
            return new BaseResponse { Success = false, Message = "Cannot change password for external users." };
        }

        // A wrong current password counts toward the lockout like a wrong sign-in, and a locked-out user cannot change the
        // password either; both answer like a wrong password.
        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (!passwordHasher.VerifyPassword(currentPassword, user.PasswordHash!, user.PasswordSalt!))
        {
            // The caller is signed in as this user: no refused sign-in carries a break-glass delay here, so it is recorded now.
            if (await RecordFailedSignInAsync(context, user, now, ct) is { } delay)
            {
                await securityAudit.RecordAsync(delay.AuditEntry(SecurityAuditActor.OfUser(user.Id)), ct);
            }

            return new BaseResponse { Success = false, Message = CurrentPasswordIncorrect };
        }

        if (!await TryClaimSignInAsync(context, user, now, ct))
        {
            return new BaseResponse { Success = false, Message = CurrentPasswordIncorrect };
        }

        try
        {
            ValidatePassword(newPassword);
        }
        catch (BeaconException ex)
        {
            return new BaseResponse { Success = false, Message = ex.Message };
        }

        // Checked against the stored hash, not the typed current password, so it holds however the current one was typed.
        if (passwordHasher.VerifyPassword(newPassword, user.PasswordHash!, user.PasswordSalt!))
        {
            return new BaseResponse { Success = false, Message = NewPasswordMustDiffer };
        }

        // A new password signs out every session the user holds (the caller's own session is signed in again by the
        // endpoint that changed it, with the stamp written here). The user chose it, so no change is pending any more.
        var (hash, salt) = passwordHasher.HashPassword(newPassword);
        user.PasswordHash = hash;
        user.PasswordSalt = salt;
        user.MustChangePassword = false;
        user.SecurityStamp = SecurityStamps.New();

        await securityAudit.StageAsync(
            context,
            new SecurityAuditEntry(SecurityAuditActions.PasswordChanged).On(SecurityAuditResources.User, user.Id),
            ct);
        await context.SaveChangesAsync(ct);
        stampExpectation?.Record(user.ExternalId, user.SecurityStamp);

        return new BaseResponse { Success = true, Message = "Password changed successfully." };
    }

    public async Task<BaseResponse> ResetPasswordAsync(int userId, string newPassword, CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);

        var user = await context.Users.FindAsync(new object[] { userId }, ct);
        if (user == null)
        {
            return new BaseResponse { Success = false, Message = "User not found." };
        }

        if (!user.IsInternalUser)
        {
            return new BaseResponse { Success = false, Message = "Cannot reset password for external users." };
        }

        try
        {
            ValidatePassword(newPassword);
        }
        catch (BeaconException ex)
        {
            return new BaseResponse { Success = false, Message = ex.Message };
        }

        // A new password signs out every session the user holds. An administrator chose it: the user replaces it at their
        // next sign-in.
        var (hash, salt) = passwordHasher.HashPassword(newPassword);
        user.PasswordHash = hash;
        user.PasswordSalt = salt;
        user.MustChangePassword = true;
        user.SecurityStamp = SecurityStamps.New();
        user.FailedSignInCount = 0;
        user.LockoutEndTime = null;
        user.LastFailedSignInTime = null;

        await securityAudit.StageAsync(
            context,
            new SecurityAuditEntry(SecurityAuditActions.PasswordReset)
                .On(SecurityAuditResources.User, user.Id)
                .With(new SecurityAuditDetails().Add("mustChangePassword", true)),
            ct);

        if (adminRoleGrants == null)
        {
            await context.SaveChangesAsync(ct);

            return new BaseResponse { Success = true, Message = "Password reset successfully." };
        }

        // A pending grant of the Admin role was reviewed against the user's old credentials: it is superseded in the same
        // transaction as the new password.
        var strategy = context.Database.CreateExecutionStrategy();
        var superseded = await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await context.Database.BeginTransactionAsync(ct);
            var outdated = await adminRoleGrants.SupersedePendingAsync(context, user.Id, ct);
            await context.SaveChangesAsync(false, ct);
            await transaction.CommitAsync(ct);
            context.ChangeTracker.AcceptAllChanges();

            return outdated;
        });
        await adminRoleGrants.NotifySupersededAsync(superseded, ct);

        return new BaseResponse { Success = true, Message = "Password reset successfully." };
    }

    public async Task<AuthenticationResult> AuthenticateInternalUserAsync(string username, string password, CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);

        var user = await FindInternalUserAsync(context, username, ct);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var passwordMatches = PasswordMatches(user, password);
        var maySignIn = MaySignIn(user, passwordMatches, out var refusedByLocalLogin);

        // The lockout (or a break-glass delay) is decided after the password check by the statement that clears the count,
        // never by the user as loaded before it: an attempt that raced a concurrent lock is refused like a wrong password.
        // The claim and the counting statements run for every refused attempt, for nobody when no count applies.
        var claimed = await TryClaimSignInAsync(context, maySignIn ? user : null, now, ct);
        if (!maySignIn || !claimed)
        {
            var delay = await RecordFailedSignInAsync(context, passwordMatches ? null : user, now, ct);

            return SignInRefused(user, refusedByLocalLogin, maySignIn || IsLockedOut(user, now), delay);
        }

        if (user.MustChangePassword)
        {
            return PasswordChangeNeeded(NewPasswordRequired, user.Id);
        }

        await UpgradePasswordHashAsync(context, user, password, ct);

        user.LastLoginAt = DateTime.UtcNow;
        await context.SaveChangesAsync(ct);

        // The stamp read with the password hash: the sign-in that follows is refused when it is no longer the user's.
        stampExpectation?.Record(user.ExternalId, user.SecurityStamp);

        return SignedIn(user);
    }

    public async Task<AuthenticationResult> CompleteRequiredPasswordChangeAsync(
        string username,
        string currentPassword,
        string newPassword,
        CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);

        var user = await FindInternalUserAsync(context, username, ct);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var passwordMatches = PasswordMatches(user, currentPassword);
        var mayChange = MaySignIn(user, passwordMatches, out _) && user.MustChangePassword;
        var claimed = await TryClaimSignInAsync(context, mayChange ? user : null, now, ct);
        if (!mayChange || !claimed)
        {
            var delay = await RecordFailedSignInAsync(context, passwordMatches ? null : user, now, ct);

            return new AuthenticationResult
            {
                Success = false,
                ErrorMessage = InvalidCredentials,
                BreakGlassDelay = delay
            };
        }

        try
        {
            ValidatePassword(newPassword);
        }
        catch (BeaconException ex)
        {
            return PasswordChangeNeeded(ex.Message, user.Id);
        }

        if (string.Equals(newPassword, currentPassword, StringComparison.Ordinal))
        {
            return PasswordChangeNeeded("The new password must differ from the one an administrator set.", user.Id);
        }

        // The user's own password from now on; a new password signs out every session the user may still hold.
        var (hash, salt) = passwordHasher.HashPassword(newPassword);
        user.PasswordHash = hash;
        user.PasswordSalt = salt;
        user.MustChangePassword = false;
        user.SecurityStamp = SecurityStamps.New();
        user.LastLoginAt = DateTime.UtcNow;

        // By the user, who is signing in: the request has no caller yet.
        await securityAudit.StageAsync(
            context,
            new SecurityAuditEntry(SecurityAuditActions.PasswordChanged)
                .On(SecurityAuditResources.User, user.Id)
                .By(SecurityAuditActor.OfUser(user.Id))
                .With(new SecurityAuditDetails().Add("required", true)),
            ct);
        await context.SaveChangesAsync(ct);
        stampExpectation?.Record(user.ExternalId, user.SecurityStamp);

        return SignedIn(user);
    }

    public async Task UpdateLastLoginAsync(int userId, CancellationToken ct = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);

        var user = await context.Users
            .Where(x => x.Id == userId)
            .FirstOrDefaultAsync(ct);
        if (user != null)
        {
            user.LastLoginAt = DateTime.UtcNow;
            await context.SaveChangesAsync(ct);
        }
    }

    // Internal users only, in a deterministic order: an exact user name (unique among active users) wins over an e-mail
    // match, and among several e-mail matches the oldest account wins.
    private static Task<BeaconUser?> FindInternalUserAsync(BeaconContext context, string username, CancellationToken ct)
    {
        return context.Users
            .Include(x => x.UserRoles)
            .ThenInclude(x => x.Role)
            .Where(x => x.IsInternalUser)
            .Where(x => x.UserName == username || x.Email == username)
            .OrderBy(x => x.UserName == username ? 0 : 1)
            .ThenBy(x => x.Id)
            .FirstOrDefaultAsync(ct);
    }

    private static AuthenticationResult SignedIn(BeaconUser user)
    {
        return new AuthenticationResult
        {
            Success = true,
            BeaconUserId = user.Id,
            User = new AuthenticatedUser
            {
                UserId = user.ExternalId,
                UserName = user.UserName,
                Email = user.Email,
                DisplayName = user.DisplayName,
                Roles = user.UserRoles
                    .Select(x => x.Role.Name)
                    .ToList()
            }
        };
    }

    // A refused password sign-in: the generic answer; the user the name resolved to and the break-glass delay the attempt
    // set, for the security audit of the attempt only (the caller never sees them).
    private static AuthenticationResult SignInRefused(BeaconUser? user, bool refusedByLocalLogin, bool lockedOut, BreakGlassDelay? delay)
    {
        return new AuthenticationResult
        {
            Success = false,
            ErrorMessage = InvalidCredentials,
            BeaconUserId = user?.Id,
            LocalLoginRefused = refusedByLocalLogin,
            LockedOut = lockedOut,
            BreakGlassDelay = delay
        };
    }

    // The right password of a user who must choose a new one first: not signed in; the user named for the security audit
    // of the refused attempt only.
    private static AuthenticationResult PasswordChangeNeeded(string message, int userId)
    {
        return new AuthenticationResult
        {
            Success = false,
            PasswordChangeRequired = true,
            ErrorMessage = message,
            BeaconUserId = userId
        };
    }

    // A missing e-mail address and an empty one are the same address.
    private static string? EmptyAsNull(string? value)
    {
        return string.IsNullOrEmpty(value) ? null : value;
    }

    // The password is verified BEFORE the account state is looked at, and against a dummy credential when there is no
    // account, so neither the answer nor its timing tells an unknown, disabled, locked-out or (with local login off)
    // non-break-glass account from a wrong password.
    private bool PasswordMatches(BeaconUser? user, string password)
    {
        return user is { PasswordHash: not null, PasswordSalt: not null }
            ? passwordHasher.VerifyPassword(password, user.PasswordHash, user.PasswordSalt)
            : VerifyAgainstDummyCredential(password);
    }

    // Local login is decided by the user name the account is stored with (exact), not by what was typed (an e-mail
    // address, another casing). A right password refused because local login is off is logged, with the user's id only.
    private bool MaySignIn([NotNullWhen(true)] BeaconUser? user, bool passwordMatches, out bool refusedByLocalLogin)
    {
        refusedByLocalLogin = false;
        if (user == null || !passwordMatches || !user.IsEnabled || user.ArchivedTime.HasValue)
        {
            return false;
        }

        if (configuration.UserManagement.LocalLogin.Permits(user.UserName))
        {
            return true;
        }

        refusedByLocalLogin = true;

        logger?.LogInformation(
            Authorization.ProjectAccess.ProjectAccessEvents.PasswordSignInRefused,
            "Password sign-in refused: local login is off and user {UserId} is not a break-glass account",
            user.Id);

        return false;
    }

    // As the user was loaded, for the security audit of a refused attempt only: whether a sign-in may proceed is decided by
    // TryClaimSignInAsync.
    private bool IsLockedOut(BeaconUser? user, DateTime now)
    {
        return CountingFor(user) != AttemptCounting.None && user?.LockoutEndTime > now;
    }

    // Which count a user's wrong passwords go to. A break-glass account (Beacon:UserManagement:LocalLogin) is never locked
    // out, so the emergency way in always opens again: it stays limited per client address by Beacon:RateLimits:Login, and
    // gets the shorter, growing delay of Beacon:RateLimits:BreakGlassThrottle only while a host turns that on.
    private AttemptCounting CountingFor(BeaconUser? user)
    {
        if (user == null)
        {
            return AttemptCounting.None;
        }

        if (configuration.UserManagement.LocalLogin.IsBreakGlass(user.UserName))
        {
            return ThrottleSettings.IsEnabled ? AttemptCounting.BreakGlassDelay : AttemptCounting.None;
        }

        return LockoutSettings.IsEnabled ? AttemptCounting.Lockout : AttemptCounting.None;
    }

    private bool AnyCountEnabled => LockoutSettings.IsEnabled || ThrottleSettings.IsEnabled;

    private LockoutOptions LockoutSettings => rateLimits?.Value.Lockout ?? new LockoutOptions();

    private BreakGlassThrottleOptions ThrottleSettings => rateLimits?.Value.BreakGlassThrottle ?? new BreakGlassThrottleOptions();

    // After the right password: one atomic statement starts the count again only while no lockout or delay holds, and zero
    // rows means the user is locked out or delayed. Deciding here, not from the user loaded before the password check,
    // refuses the attempts that were in flight when a concurrent one locked the user. A refused attempt (no user) runs the
    // same statement for nobody.
    private async Task<bool> TryClaimSignInAsync(BeaconContext context, BeaconUser? user, DateTime now, CancellationToken ct)
    {
        if (!AnyCountEnabled)
        {
            return true;
        }

        var counted = CountingFor(user) != AttemptCounting.None;
        var userId = counted ? user!.Id : 0;
        var claimed = await context.Users
            .Where(x => x.Id == userId)
            .Where(x => x.LockoutEndTime == null || x.LockoutEndTime <= now)
            .ExecuteUpdateAsync(
                x => x
                    .SetProperty(y => y.FailedSignInCount, 0)
                    .SetProperty(y => y.LockoutEndTime, (DateTime?)null)
                    .SetProperty(y => y.LastFailedSignInTime, (DateTime?)null),
                ct);

        return !counted || claimed > 0;
    }

    // Every refused password sign-in runs the same statements (the count and the lock; with the break-glass delay on, also the
    // delay and its read-back), so a wrong password for an existing user costs what one for an unknown, locked-out, delayed or
    // refused account costs: the count goes up only
    // for the user a wrong password was sent for (no row matches otherwise) and only while that user is neither locked out nor
    // delayed; it starts again at one when the previous wrong password is a lockout duration (for a break-glass account, the
    // throttle's reset time) old. For an account that can be locked, the statement that reaches the threshold locks it and
    // starts the count again; for a break-glass account, every wrong password from the threshold on sets a delay that doubles
    // with the count, up to the longest one, and keeps the count. Each is one atomic update, so concurrent attempts are all
    // counted and exactly one of them locks or delays. A delay is returned, not recorded: the one security audit event every
    // refused attempt writes carries it (BreakGlassDelay).
    private async Task<BreakGlassDelay?> RecordFailedSignInAsync(BeaconContext context, BeaconUser? wrongPasswordUser, DateTime now, CancellationToken ct)
    {
        if (!AnyCountEnabled)
        {
            return null;
        }

        var lockout = LockoutSettings;
        var throttle = ThrottleSettings;
        var counting = CountingFor(wrongPasswordUser);
        var countedUserId = counting == AttemptCounting.None ? 0 : wrongPasswordUser!.Id;
        var lockoutUserId = counting == AttemptCounting.Lockout ? countedUserId : 0;
        var delayedUserId = counting == AttemptCounting.BreakGlassDelay ? countedUserId : 0;
        var countStartsAgainAt = now.Subtract(counting == AttemptCounting.BreakGlassDelay ? throttle.ResetAfter : lockout.Duration);
        var maxFailedAttempts = lockout.MaxFailedAttempts;
        var lockedUntil = now.Add(lockout.Duration);

        await context.Users
            .Where(x => x.Id == countedUserId)
            .Where(x => x.LockoutEndTime == null || x.LockoutEndTime <= now)
            .ExecuteUpdateAsync(
                x => x
                    .SetProperty(
                        y => y.FailedSignInCount,
                        y => y.LastFailedSignInTime == null || y.LastFailedSignInTime <= countStartsAgainAt ? 1 : y.FailedSignInCount + 1)
                    .SetProperty(y => y.LastFailedSignInTime, now),
                ct);

        var locked = await context.Users
            .Where(x => x.Id == lockoutUserId)
            .Where(x => x.FailedSignInCount >= maxFailedAttempts)
            .Where(x => x.LockoutEndTime == null || x.LockoutEndTime <= now)
            .ExecuteUpdateAsync(
                x => x
                    .SetProperty(y => y.LockoutEndTime, lockedUntil)
                    .SetProperty(y => y.FailedSignInCount, 0)
                    .SetProperty(y => y.LastFailedSignInTime, (DateTime?)null),
                ct);

        // Decided by the configuration, never by the name: with the delay on, every refused attempt runs its statements.
        var delay = throttle.IsEnabled ? await DelayBreakGlassAsync(context, delayedUserId, throttle, now, ct) : null;
        if (locked > 0)
        {
            LogRefusedFor(lockoutUserId, lockout.Duration, maxFailedAttempts, breakGlass: false);

            // No unit of work to join: the lock is already written by the statement before.
            await securityAudit.RecordAsync(
                new SecurityAuditEntry(SecurityAuditActions.UserLockedOut)
                    .On(SecurityAuditResources.User, lockoutUserId)
                    .By(SecurityAuditActor.Anonymous)
                    .With(new SecurityAuditDetails()
                        .Add("failedAttempts", maxFailedAttempts)
                        .Add("lockoutMinutes", lockout.DurationMinutes)
                        .Add("lockedUntil", lockedUntil)),
                ct);
        }

        if (delay != null)
        {
            LogRefusedFor(delay.UserId, TimeSpan.FromSeconds(delay.DelaySeconds), delay.FailedAttempts, breakGlass: true);
        }

        return delay;
    }

    // The break-glass delay: from the threshold on, the delay set by a wrong password doubles with every further one (the
    // count is kept), up to the longest. One statement; the ladder of delays is sent as parameters. The row is read back for
    // every attempt (none for nobody), whether a delay was set or not.
    private static async Task<BreakGlassDelay?> DelayBreakGlassAsync(
        BeaconContext context,
        int userId,
        BreakGlassThrottleOptions throttle,
        DateTime now,
        CancellationToken ct)
    {
        var threshold = Math.Max(throttle.FailedAttemptsBeforeDelay, 1);
        var until0 = now.Add(throttle.DelayAfter(0));
        var until1 = now.Add(throttle.DelayAfter(1));
        var until2 = now.Add(throttle.DelayAfter(2));
        var until3 = now.Add(throttle.DelayAfter(3));
        var until4 = now.Add(throttle.DelayAfter(4));
        var until5 = now.Add(throttle.DelayAfter(5));
        var until6 = now.Add(throttle.DelayAfter(6));
        var longest = now.Add(throttle.DelayAfter(BreakGlassThrottleOptions.MaxDoublings));
        var delayed = await context.Users
            .Where(x => x.Id == userId)
            .Where(x => x.FailedSignInCount >= threshold)
            .Where(x => x.LockoutEndTime == null || x.LockoutEndTime <= now)
            .ExecuteUpdateAsync(
                x => x.SetProperty(
                    y => y.LockoutEndTime,
                    y => y.FailedSignInCount >= threshold + 7 ? longest
                        : y.FailedSignInCount >= threshold + 6 ? until6
                        : y.FailedSignInCount >= threshold + 5 ? until5
                        : y.FailedSignInCount >= threshold + 4 ? until4
                        : y.FailedSignInCount >= threshold + 3 ? until3
                        : y.FailedSignInCount >= threshold + 2 ? until2
                        : y.FailedSignInCount >= threshold + 1 ? until1
                        : until0),
                ct);

        var state = await context.Users
            .Where(x => x.Id == userId)
            .Select(x =>
                new
                {
                    x.FailedSignInCount,
                    x.LockoutEndTime
                })
            .FirstOrDefaultAsync(ct);

        return delayed > 0 && state?.LockoutEndTime is { } until
            ? new BreakGlassDelay(userId, state.FailedSignInCount, until, (int)(until - now).TotalSeconds)
            : null;
    }

    // A lockout, or a break-glass account's delay, with its length in seconds; ids and counts only.
    private void LogRefusedFor(int userId, TimeSpan duration, int failedAttempts, bool breakGlass)
    {
        logger?.LogWarning(
            Authorization.ProjectAccess.ProjectAccessEvents.UserLockedOut,
            "User {UserId} refused password sign-in for {LockoutSeconds} seconds after {FailedAttempts} wrong passwords (break-glass delay: {BreakGlassDelay})",
            userId,
            (int)duration.TotalSeconds,
            failedAttempts,
            breakGlass);
    }

    private bool VerifyAgainstDummyCredential(string password)
    {
        passwordHasher.VerifyPassword(password, DummyPasswordHash, DummyPasswordSalt);

        return false;
    }

    // A hash written with weaker parameters is replaced by one of the password just verified, at the current parameters.
    // The same password, so the user's sessions stay. Written only while the stored credential is still the one verified:
    // a password changed in the meantime is never replaced by the old one.
    private async Task UpgradePasswordHashAsync(BeaconContext context, BeaconUser user, string password, CancellationToken ct)
    {
        var verifiedHash = user.PasswordHash!;
        var verifiedSalt = user.PasswordSalt!;
        if (!passwordHasher.NeedsRehash(verifiedHash))
        {
            return;
        }

        var (hash, salt) = passwordHasher.HashPassword(password);
        var upgraded = await context.Users
            .Where(x => x.Id == user.Id)
            .Where(x => x.PasswordHash == verifiedHash)
            .Where(x => x.PasswordSalt == verifiedSalt)
            .ExecuteUpdateAsync(
                x => x
                    .SetProperty(y => y.PasswordHash, hash)
                    .SetProperty(y => y.PasswordSalt, salt),
                ct);

        if (upgraded > 0)
        {
            logger?.LogInformation("The password hash of user {UserId} was upgraded to the current parameters at sign-in", user.Id);
        }
    }

    private void ValidatePassword(string password)
    {
        if (password.Length < configuration.UserManagement.MinimumPasswordLength)
        {
            throw new BeaconException($"Password must be at least {configuration.UserManagement.MinimumPasswordLength} characters long.");
        }

        if (configuration.UserManagement.RequirePasswordComplexity)
        {
            var hasUppercase = password.Any(char.IsUpper);
            var hasLowercase = password.Any(char.IsLower);
            var hasDigit = password.Any(char.IsDigit);
            var hasSpecial = password.Any(c => !char.IsLetterOrDigit(c));

            if (!hasUppercase || !hasLowercase || !hasDigit || !hasSpecial)
            {
                throw new BeaconException("Password must contain at least one uppercase letter, one lowercase letter, one digit, and one special character.");
            }
        }
    }

    // A disabled or archived user has no working API keys, and re-enabling them brings none back. Their keys are
    // revoked in the same unit of work as the change (one SaveChangesAsync, so one transaction) whenever the user is
    // saved disabled or archived — again on every such save, so it is idempotent — and on the re-enable itself, which
    // also catches a key issued while the user was being disabled and a key of a user disabled before this rule
    // existed. Already revoked keys keep their first revocation time.
    // The keys are enumerated before the save, so a key stored concurrently (approved before the change, inserted after
    // the enumeration) escapes the revocation; advancing the user's API-key generation in the same save makes that key
    // carry a generation that is no longer theirs, and validation refuses it.
    // A change that can leave no enabled super admin runs in a serializable transaction (the count and the write see the
    // same rows, so two concurrent changes cannot both pass); a conflict with a concurrent change is a 409 to retry. A
    // refusal is recorded once the transaction has ended.
    private async Task<BaseResponse> InLastSuperAdminTransactionAsync(Func<BeaconContext, Task<GuardedChange>> change, CancellationToken ct)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);

        var strategy = context.Database.CreateExecutionStrategy();

        GuardedChange result;
        try
        {
            result = await strategy.ExecuteAsync(async () =>
            {
                context.ChangeTracker.Clear();

                await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                var changed = await change(context);
                await transaction.CommitAsync(ct);

                return changed;
            });
        }
        catch (Exception ex) when (DbSerializationConflict.IsSerializationConflict(ex))
        {
            throw new BeaconConflictException("The super admins changed concurrently; reload and retry.");
        }

        if (result.Refusal != null)
        {
            await securityAudit.RecordAsync(result.Refusal, ct);
        }

        await NotifySupersededAdminGrantsAsync(result.Superseded, ct);

        return result.Response;
    }

    private static async Task<bool> IsLastEnabledSuperAdminAsync(BeaconContext context, CancellationToken ct)
    {
        var enabledSuperAdminCount = await context.Users
            .Where(x => x.IsSuperAdmin)
            .Where(x => x.IsEnabled)
            .CountAsync(ct);

        return enabledSuperAdminCount <= 1;
    }

    private static GuardedChange RefusedLastSuperAdmin(int userId, string message, string attempt)
    {
        return new GuardedChange(
            new BaseResponse { Success = false, Message = message },
            new SecurityAuditEntry(SecurityAuditActions.LastSuperAdminChangeRefused)
                .On(SecurityAuditResources.User, userId)
                .Ending(SecurityAuditOutcomes.Refused)
                .With(new SecurityAuditDetails().AddCode("attempt", attempt)));
    }

    private sealed record GuardedChange(BaseResponse Response, SecurityAuditEntry? Refusal = null, ChangeApprovals.ChangeSubmission? Superseded = null);

    // The user's security stamp changes in this unit of work: their pending grants of the Admin role are superseded with it.
    private async Task<ChangeApprovals.ChangeSubmission?> SupersedeAdminGrantsAsync(BeaconContext context, int userId, CancellationToken ct)
    {
        return adminRoleGrants == null ? null : await adminRoleGrants.SupersedePendingAsync(context, userId, ct);
    }

    // After the commit: the requesters of the superseded grants are told.
    private Task NotifySupersededAdminGrantsAsync(ChangeApprovals.ChangeSubmission? superseded, CancellationToken ct)
    {
        return adminRoleGrants?.NotifySupersededAsync(superseded, ct) ?? Task.CompletedTask;
    }

    private Task<int> RevokeApiKeysAsync(BeaconContext context, BeaconUser user, CancellationToken ct)
    {
        return UserApiKeys.RevokeAllAsync(context, user, timeProvider.GetUtcNow().UtcDateTime, ct);
    }

    private static Task<List<NewUserRole>> NewUserRolesAsync(BeaconContext context, IEnumerable<int> roleIds, CancellationToken ct)
    {
        var ids = roleIds.ToList();

        return context.Roles
            .Where(x => ids.Contains(x.Id))
            .Select(x => new NewUserRole(x.Id, x.Name))
            .ToListAsync(ct);
    }

    // The Admin role among the roles a new user is created with, while the workflow reviews its grants: its id, else null.
    private int? GovernedAdminGrant(IEnumerable<NewUserRole> roles)
    {
        if (!configuration.ApprovalWorkflow.Covers(Data.Enums.ChangeApprovalKind.AdminRoleGrant))
        {
            return null;
        }

        return roles
            .Where(x => ChangeApprovals.AdminRoleGrantApproval.IsAdminRole(x.Name))
            .Select(x => (int?)x.Id)
            .FirstOrDefault();
    }

    // The new user with its other roles and the request of its Admin role's grant, in one transaction: the user saved first
    // (the request names its id), then the request with the events. Through the execution strategy; a retry starts from a
    // clean tracker with a new user object.
    private async Task CreateWithAdminGrantAsync(
        BeaconContext context,
        Func<BeaconUser> newUser,
        bool isInternalUser,
        List<int> grantedRoleIds,
        ChangeApprovals.ChangeRequester requester,
        int adminRoleId,
        CancellationToken ct)
    {
        var strategy = context.Database.CreateExecutionStrategy();
        var (userId, submission) = await strategy.ExecuteAsync(async () =>
        {
            context.ChangeTracker.Clear();
            await using var transaction = await context.Database.BeginTransactionAsync(ct);

            var user = newUser();
            context.Users.Add(user);
            await context.SaveChangesAsync(ct);

            var submitted = await adminRoleGrants!.SubmitAsync(context, requester, user, adminRoleId, ct);
            await securityAudit.SaveWithEventsAsync(
                context,
                () => [UserCreated(user.Id, isInternalUser, grantedRoleIds), .. ChangeApprovals.ChangeApprovalAuditEntries.Submitted(submitted)],
                ct);
            await transaction.CommitAsync(ct);

            return (user.Id, submitted);
        });

        adminRoleGrants!.LogSubmitted(submission, userId);
    }

    // The external user of this identity provider and subject, signed in (last sign-in time written): null when there is
    // none, refused when archived or disabled.
    private static async Task<BeaconUserData?> SignInExistingExternalUserAsync(
        BeaconContext context,
        string externalId,
        string identityProvider,
        CancellationToken ct)
    {
        // Archived rows included: an archived subject is refused below instead of being provisioned again.
        var existingData = await context.Users
            .IgnoreQueryFilters()
            .Where(x => x.ExternalId == externalId)
            .Where(x => x.IdentityProvider == identityProvider)
            .Select(x =>
                new
                {
                    x.Id,
                    x.ExternalId,
                    x.IdentityProvider,
                    x.UserName,
                    x.Email,
                    x.DisplayName,
                    x.IsInternalUser,
                    x.IsSuperAdmin,
                    x.IsEnabled,
                    x.ArchivedTime,
                    x.CreatedTime,
                    x.TokensValidAfter,
                    Roles = x.UserRoles.Select(y =>
                        new BeaconRoleData
                        {
                            Id = y.Role.Id,
                            Name = y.Role.Name,
                            Description = y.Role.Description,
                            IsSystemRole = y.Role.IsSystemRole,
                            Level = y.Role.Level
                        }).ToList()
                })
            .FirstOrDefaultAsync(ct);

        if (existingData == null)
        {
            return null;
        }

        if (existingData.ArchivedTime.HasValue)
        {
            throw new BeaconException("This account has been archived.");
        }

        if (!existingData.IsEnabled)
        {
            throw new BeaconException("This account has been disabled.");
        }

        var now = DateTime.UtcNow;
        await context.Users
            .Where(x => x.Id == existingData.Id)
            .ExecuteUpdateAsync(x => x.SetProperty(u => u.LastLoginAt, now), ct);

        return new BeaconUserData
        {
            Id = existingData.Id,
            ExternalId = existingData.ExternalId,
            IdentityProvider = existingData.IdentityProvider,
            UserName = existingData.UserName,
            Email = existingData.Email,
            DisplayName = existingData.DisplayName,
            IsInternalUser = existingData.IsInternalUser,
            IsSuperAdmin = existingData.IsSuperAdmin,
            IsEnabled = existingData.IsEnabled,
            LastLoginAt = now,
            CreatedTime = existingData.CreatedTime,
            TokensValidAfter = existingData.TokensValidAfter,
            Roles = existingData.Roles
        };
    }

    private static SecurityAuditEntry UserCreated(int userId, bool isInternalUser, IReadOnlyCollection<int> roleIds)
    {
        return new SecurityAuditEntry(SecurityAuditActions.UserCreated)
            .On(SecurityAuditResources.User, userId)
            .With(new SecurityAuditDetails()
                .Add("internal", isInternalUser)
                .Add("roleIds", roleIds));
    }

    private static SecurityAuditEntry RolesChanged(int userId, IReadOnlyCollection<int> addedRoleIds, IReadOnlyCollection<int> removedRoleIds)
    {
        return new SecurityAuditEntry(SecurityAuditActions.RolesChanged)
            .On(SecurityAuditResources.User, userId)
            .With(new SecurityAuditDetails()
                .Add("addedRoleIds", addedRoleIds)
                .Add("removedRoleIds", removedRoleIds));
    }

    private sealed record NewUserRole(int Id, string Name);

    private enum AttemptCounting
    {
        None,
        Lockout,
        BreakGlassDelay
    }
}
