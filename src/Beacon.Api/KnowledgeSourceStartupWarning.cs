using Microsoft.Extensions.Options;
using Beacon.Core.Configuration;

namespace Beacon.Api;

/// <summary>
/// Warns once at startup when <c>Beacon:KnowledgeSources:Enabled</c> is on and <c>AllowedHosts</c> is empty: any https
/// Confluence host is then accepted for a knowledge source. Nothing is logged while the feature is off or a host list is
/// set. Configuration names only (§1.11).
/// </summary>
internal sealed class KnowledgeSourceStartupWarning(
    IOptions<KnowledgeSourceOptions> options,
    ILogger<KnowledgeSourceStartupWarning> logger) : IStartupFilter
{
    internal static readonly EventId AllowedHostsEmptyEvent = new(9125, "KnowledgeSourceAllowedHostsEmpty");

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        Warn();

        return next;
    }

    internal void Warn()
    {
        var value = options.Value;
        if (!value.Enabled || value.AllowedHosts.Count > 0)
        {
            return;
        }

        logger.LogWarning(
            AllowedHostsEmptyEvent,
            "{Section}:{Enabled} is on and {Section}:{AllowedHosts} is empty: a knowledge source may reach any https Confluence host. List the hosts it may reach in {Section}:{AllowedHosts}",
            KnowledgeSourceOptions.SectionName,
            nameof(KnowledgeSourceOptions.Enabled),
            KnowledgeSourceOptions.SectionName,
            nameof(KnowledgeSourceOptions.AllowedHosts),
            KnowledgeSourceOptions.SectionName,
            nameof(KnowledgeSourceOptions.AllowedHosts));
    }
}
