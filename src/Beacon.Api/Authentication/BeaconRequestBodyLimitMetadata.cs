using Microsoft.AspNetCore.Builder;

namespace Beacon.Api.Authentication;

/// <summary>
/// Endpoint metadata for a route whose request body has a bound of its own, in place of
/// <c>Beacon:RequestLimits:ApiMaxBodyBytes</c>: <see cref="BeaconRequestLimitsMiddleware"/> applies it to that route only. A
/// lower limit of the host's server still wins.
/// </summary>
internal sealed record BeaconRequestBodyLimitMetadata(long MaxBytes);

internal static class BeaconRequestBodyLimitEndpointExtensions
{
    public static TBuilder WithBeaconRequestBodyLimit<TBuilder>(this TBuilder builder, long maxBytes)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.Add(x => x.Metadata.Add(new BeaconRequestBodyLimitMetadata(maxBytes)));

        return builder;
    }
}
