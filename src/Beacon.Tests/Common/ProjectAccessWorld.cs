using Beacon.Core;
using Beacon.Core.Authorization;
using Beacon.Core.Authorization.ProjectAccess;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Beacon.Core.SecurityAudit;

namespace Beacon.Tests.Common;

/// <summary>
/// The real project access stack (actor accessor, evaluator, default membership and ceiling sources, permission accessor)
/// over in-memory users, projects, data sources, links and memberships, with user management on — no database (§4.7).
/// Every context reads the lists as they are, so a change made between two DI scopes shows in the second, as a database
/// change shows on the next request. Rows the code adds (audit rows, signals) land in <see cref="Saved"/>.
/// </summary>
internal sealed class ProjectAccessWorld
{
    public List<BeaconUser> Users { get; } = [];

    public List<Project> Projects { get; } = [];

    public List<DataSource> DataSources { get; } = [];

    public List<ProjectDataSource> Links { get; } = [];

    public List<ProjectMember> Members { get; } = [];

    public List<object> Saved { get; } = [];

    /// <summary>The security audit events handlers resolved from <see cref="Register"/> recorded, by the request's caller.</summary>
    public RecordingSecurityAudit Audit { get; } = new();

    /// <summary>Whether the host runs Beacon user management (default: it does).</summary>
    public bool UserManagement { get; set; } = true;

    /// <summary><c>Beacon:Authorization:RequireProjectMembership</c> (default: off).</summary>
    public bool RequireProjectMembership { get; set; }

    /// <summary>
    /// The contexts' transactions: their connection is never opened, so a transaction is a stand-in recorded here (its
    /// isolation level, commits).
    /// </summary>
    public SqlCapture Transactions { get; } = new();

    /// <summary>When set, every SaveChanges of the world's contexts throws it (after recording what it added).</summary>
    public Exception? SaveFailure { get; set; }

    private Dictionary<Type, Func<object>> Served { get; } = [];

    public IReadOnlyList<McpAuditLog> AuditLogs => Saved
        .OfType<McpAuditLog>()
        .ToList();

    public BeaconUser User(int id, string externalId, int roleLevel = RoleService.RoleLevels.Editor)
    {
        var user = new BeaconUser
        {
            Id = id,
            ExternalId = externalId,
            UserName = externalId,
            IsEnabled = true,
            UserRoles = [new BeaconUserRole { UserId = id, Role = new BeaconRole { Name = $"Level {roleLevel}", Level = roleLevel } }]
        };
        Users.Add(user);

        return user;
    }

    /// <summary>
    /// A user holding the functional roles of <paramref name="permissions"/> (by their default names, at level 0) and, when
    /// <paramref name="roleLevel"/> is above 0, a global role of that level.
    /// </summary>
    public BeaconUser FunctionalUser(int id, string externalId, int roleLevel, params string[] permissions)
    {
        var user = User(id, externalId, roleLevel);
        if (roleLevel <= 0)
        {
            user.UserRoles.Clear();
        }

        foreach (var permission in permissions)
        {
            user.UserRoles.Add(new BeaconUserRole
            {
                UserId = id,
                Role = new BeaconRole { Name = permission, Level = RoleService.RoleLevels.Functional }
            });
        }

        return user;
    }

    public Project Project(int id, bool requiresMembership = false)
    {
        var project = new Project { Id = id, Name = $"Project {id}", RequiresMembership = requiresMembership };
        Projects.Add(project);

        return project;
    }

    public DataSource Source(int id, params int[] projectIds)
    {
        var source = new DataSource
        {
            Id = id,
            Name = $"source {id}",
            DataSourceType = DataSourceType.Database,
            DatabaseEngineType = DatabaseEngineType.PostgreSQL,
            EncryptedConnectionData = "encrypted"
        };
        DataSources.Add(source);
        foreach (var projectId in projectIds)
        {
            Links.Add(new ProjectDataSource
            {
                ProjectId = projectId,
                DataSourceId = id,
                Project = Projects.First(x => x.Id == projectId),
                DataSource = source
            });
        }

        return source;
    }

    public ProjectMember Member(int projectId, int userId, ProjectRole role)
    {
        var member = new ProjectMember { ProjectId = projectId, UserId = userId, Role = role };
        Members.Add(member);

        return member;
    }

    /// <summary>Serves <paramref name="rows"/> from every context of the world as well, as they are when it is read.</summary>
    public void Serve<T>(List<T> rows) where T : class
    {
        Served[typeof(T)] = () => RecordingBeaconContext.MemorySet(rows, Saved);
    }

    /// <summary>
    /// Serves <paramref name="rows"/> and the rows of <typeparamref name="T"/> the code added (in <see cref="Saved"/>), so a
    /// later read or bulk write in another context finds a row an earlier one added.
    /// </summary>
    public void ServeWithSaved<T>(List<T> rows) where T : class
    {
        Served[typeof(T)] = () => RecordingBeaconContext.MemorySet(rows, Saved, rows.Concat(Saved.OfType<T>()));
    }

    public IDbContextFactory<BeaconContext> Factory()
    {
        var factory = new Mock<IDbContextFactory<BeaconContext>>();
        factory
            .Setup(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new RecordingBeaconContext(Sets(), Saved, Transactions, ThrowSaveFailure));

        return factory.Object;
    }

    /// <summary>
    /// Registers the access stack over this world: the real actor accessor (it reads the registered
    /// <see cref="IBeaconRequestPrincipal"/>; without one, the request of a registered <c>IHttpContextAccessor</c> as a
    /// web host reads it, and without that no request, as on a worker host), evaluator and default sources. The authorization provider lets every signed-in
    /// caller write, as an Editor's would.
    /// </summary>
    public void Register(IServiceCollection services)
    {
        var configuration = new BeaconConfiguration();
        configuration.UserManagement.Enabled = UserManagement;
        configuration.Authorization.Enabled = true;
        var provider = new Mock<IBeaconAuthorizationProvider>();
        provider.Setup(x => x.HasWritePermissionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        provider.Setup(x => x.HasReadPermissionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        provider.Setup(x => x.AllowsFunctionalPermissionAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);

        services.AddLogging();
        services.AddSingleton(configuration);
        services.AddSingleton(Factory());
        services.AddSingleton(provider.Object);
        services.AddSingleton(Options.Create(new ProjectAuthorizationOptions { RequireProjectMembership = RequireProjectMembership }));
        services.AddSingleton(new UnmarkedSystemWorkLog(TimeProvider.System, NullLogger<UnmarkedSystemWorkLog>.Instance));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<OwnerRunsAsSystemLog>();
        services.AddScoped<ISystemWorkScope, SystemWorkScope>();
        services.TryAddSingleton<IBeaconRequestPrincipal>(x => x.GetService<IHttpContextAccessor>() is { } accessor
            ? TestRequestPrincipal.Of(accessor)
            : new NoRequestPrincipal());
        services.AddScoped<IRunAsScope, RunAsScope>();
        services.AddScoped<IBeaconActorAccessor, BeaconActorAccessor>();
        Audit.ResolveUser = x => Users.FirstOrDefault(y => y.ExternalId == x)?.Id;
        services.AddScoped<ISecurityAuditRecorder>(x => Audit.For(x.GetRequiredService<IBeaconActorAccessor>()));
        services.AddSingleton<IProjectMembershipSource, DatabaseProjectMembershipSource>();
        services.AddSingleton<IRunAsCeilingSource, DatabaseRunAsCeilingSource>();
        services.AddScoped<IProjectAccessEvaluator, ProjectAccessEvaluator>();
        services.AddSingleton(Options.Create(new RoleMappingOptions()));
        services.AddSingleton<BeaconPermissionLog>();
        services.AddScoped<IBeaconPermissionAccessor, BeaconPermissionAccessor>();
    }

    private void ThrowSaveFailure()
    {
        if (SaveFailure != null)
        {
            throw SaveFailure;
        }
    }

    private Dictionary<Type, object> Sets()
    {
        var sets = new Dictionary<Type, object>
        {
            [typeof(BeaconUser)] = RecordingBeaconContext.MemorySet(Users, Saved),
            [typeof(Project)] = RecordingBeaconContext.MemorySet(Projects, Saved),
            [typeof(DataSource)] = RecordingBeaconContext.MemorySet(DataSources, Saved),
            [typeof(ProjectDataSource)] = RecordingBeaconContext.MemorySet(Links, Saved),
            [typeof(ProjectMember)] = RecordingBeaconContext.MemorySet(Members, Saved),
            [typeof(BeaconUserRole)] = RecordingBeaconContext.MemorySet(
                Users
                    .SelectMany(x => x.UserRoles)
                    .ToList(),
                Saved),
            [typeof(ProjectDocumentation)] = RecordingBeaconContext.MemorySet(new List<ProjectDocumentation>(), Saved),
            [typeof(GitHubRepository)] = RecordingBeaconContext.MemorySet(new List<GitHubRepository>(), Saved),
            [typeof(ProjectImportedDocument)] = RecordingBeaconContext.MemorySet(new List<ProjectImportedDocument>(), Saved)
        };
        foreach (var served in Served)
        {
            sets[served.Key] = served.Value();
        }

        return sets;
    }
}
