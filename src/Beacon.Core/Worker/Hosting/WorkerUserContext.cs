using Beacon.Core.Authorization;

namespace Beacon.Core.Worker.Hosting;

/// <summary>
/// The <see cref="IBeaconUserContext"/> of a process that serves no request: nobody is signed in. It decides no access;
/// who a job acts as comes from <see cref="IRunAsScope"/> or <see cref="ISystemWorkScope"/>.
/// </summary>
internal sealed class WorkerUserContext : IBeaconUserContext
{
    public string? UserId => null;

    public string? UserName => null;

    public string? DisplayName => null;

    public string? Email => null;

    public IEnumerable<string> Claims => [];

    public IDictionary<string, object> Metadata { get; } = new Dictionary<string, object>();

    public bool IsAuthenticated => false;

    public bool HasClaim(string claimType, string? claimValue = null) => false;
}
