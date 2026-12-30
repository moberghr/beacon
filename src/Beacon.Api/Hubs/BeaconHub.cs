using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace Beacon.Api.Hubs;

/// <summary>
/// Real-time push channel for the React shell. Server publishes to authenticated users
/// via <see cref="IHubContext{BeaconHub}"/>; clients receive events scoped to their user id.
/// Admits a session of the <c>Cookies</c> scheme; <c>MapBeaconApi</c> also admits the host's schemes in
/// <c>Authentication.HostSchemes</c>, when it names some.
/// </summary>
[Authorize(AuthenticationSchemes = Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.AuthenticationScheme)]
public sealed class BeaconHub : Hub
{
}

public static class BeaconHubEventNames
{
    public const string JobStatusChanged = "JobStatusChanged";
    public const string ApprovalUpdated = "ApprovalUpdated";
}

public sealed record JobStatusChangedEvent(string JobId, string State, DateTimeOffset Timestamp);
public sealed record ApprovalUpdatedEvent(int ApprovalId, string Status);
