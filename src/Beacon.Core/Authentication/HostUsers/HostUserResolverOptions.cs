using System.Collections.Concurrent;

namespace Beacon.Core.Authentication;

/// <summary>What a host user resolver may give, and for how long its answer is kept. Set in code only.</summary>
public sealed class HostUserResolverOptions
{
    /// <summary>The longest <see cref="CacheDuration"/>.</summary>
    public static readonly TimeSpan MaxCacheDuration = TimeSpan.FromMinutes(15);

    /// <summary>
    /// How long an answer is kept per session user, in each process: a change in the host takes effect within this time.
    /// Zero asks on every request. At most 15 minutes. Default: 2 minutes.
    /// </summary>
    public TimeSpan CacheDuration { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Whether the resolver may give the <c>Admin</c> role. Off by default: the name is ignored, with a Warning. While
    /// the approval workflow reviews grants of the Admin role (<see cref="ApprovalWorkflowOptions.CoversAdminRoleGrants"/>)
    /// it gives the role to nobody new, whatever this says; an Admin role it gave earlier stays while it still names it.
    /// </summary>
    public bool AllowAdminRole { get; set; }

    /// <summary>
    /// Whether the resolver may give the functional roles (Approver, Auditor and so on). Off by default: the names are
    /// ignored, with a Warning. With separation of duties on, a set of roles that conflicts gives none of them.
    /// </summary>
    public bool AllowFunctionalRoles { get; set; }

    internal void Validate()
    {
        if (CacheDuration < TimeSpan.Zero || CacheDuration > MaxCacheDuration)
        {
            throw new InvalidOperationException(
                $"{nameof(HostUserResolverOptions)}.{nameof(CacheDuration)} must be between zero and {MaxCacheDuration.TotalMinutes:0} minutes.");
        }
    }
}

/// <summary>Registered while the host uses a resolver: its presence is what turns the feature on.</summary>
internal sealed class HostUserResolverRegistration(HostUserResolverOptions options)
{
    public HostUserResolverOptions Options { get; } = options;

    /// <summary>The user ids whose withheld roles were already logged in this process, so a Warning is not repeated.</summary>
    public ConcurrentDictionary<int, byte> WithheldRolesWarned { get; } = new();

    /// <summary>Set when <c>UseBeaconAuthentication</c> put the resolver's step in the pipeline; startup fails otherwise.</summary>
    public bool InPipeline { get; set; }
}
