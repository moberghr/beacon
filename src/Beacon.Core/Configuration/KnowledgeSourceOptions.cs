using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Beacon.Core.Configuration;

/// <summary>
/// Whether this deployment imports pages from external documentation sites (Confluence Cloud) into projects, which sites
/// those knowledge sources may reach, and how many pages one sync may import, bound from <c>Beacon:KnowledgeSources</c>.
/// The switch is a deployment lock no Admin setting lifts: while it is off the knowledge-source routes are not mapped, no
/// source is created, changed, tested or synced whoever asks (an Admin included, and any in-process caller), the nightly
/// job runs nothing, and the host policy refuses every site.
/// </summary>
public sealed class KnowledgeSourceOptions
{
    public const string SectionName = "Beacon:KnowledgeSources";

    /// <summary>The default of <see cref="MaxPagesPerSync"/>.</summary>
    public const int DefaultMaxPagesPerSync = 5_000;

    /// <summary>The largest <see cref="MaxPagesPerSync"/> accepted.</summary>
    public const int MaxAllowedPagesPerSync = 100_000;

    /// <summary>Maps the knowledge-source routes and allows sources to connect and sync. Default false.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// The site hosts a knowledge source may reach: exact host names, or <c>*.example.com</c> for any host below
    /// <c>example.com</c> (not <c>example.com</c> itself, and at least two labels after <c>*.</c>); case-insensitive, ASCII
    /// only (an internationalised name in its <c>xn--</c> form), never an IP address. Empty (the default) leaves hosts
    /// unrestricted, which the regulated profile refuses while <see cref="Enabled"/> is on. The names are matched as the
    /// site URL writes them; the addresses they resolve to are judged when the client connects, by the outbound address
    /// rules of <c>Beacon:DataSources:Outbound</c>.
    /// </summary>
    public List<string> AllowedHosts { get; set; } = [];

    /// <summary>The most pages one sync of a knowledge source imports. Default 5,000; between 1 and <see cref="MaxAllowedPagesPerSync"/>.</summary>
    public int MaxPagesPerSync { get; set; } = DefaultMaxPagesPerSync;

    /// <summary>Whether these options meet the regulated profile: knowledge sources off, or on with a host list.</summary>
    internal bool MeetsRegulatedProfile => !Enabled || AllowedHosts.Count > 0;

    /// <summary>The options as <paramref name="configuration"/> sets them, for a judge that has no bound options.</summary>
    internal static KnowledgeSourceOptions From(IConfiguration configuration)
    {
        return configuration.GetSection(SectionName).Get<KnowledgeSourceOptions>() ?? new KnowledgeSourceOptions();
    }
}

/// <summary>
/// Refuses at startup an <see cref="KnowledgeSourceOptions.AllowedHosts"/> entry that is not a site host name (named by
/// its position, never its value) and a <see cref="KnowledgeSourceOptions.MaxPagesPerSync"/> out of range.
/// </summary>
internal sealed class KnowledgeSourceOptionsValidator : IValidateOptions<KnowledgeSourceOptions>
{
    public ValidateOptionsResult Validate(string? name, KnowledgeSourceOptions options)
    {
        var failures = new List<string>();

        var invalid = options.AllowedHosts
            .Select((x, i) => (Entry: x, Index: i))
            .Where(x => !IsHostPattern(x.Entry))
            .Select(x => x.Index)
            .ToList();
        if (invalid.Count > 0)
        {
            failures.Add(
                $"{KnowledgeSourceOptions.SectionName}:{nameof(KnowledgeSourceOptions.AllowedHosts)} entries {string.Join(", ", invalid)} are not site host names: use a host name or *.example.com (at least two labels after *.), without a scheme, port, path or IP address.");
        }

        if (options.MaxPagesPerSync is < 1 or > KnowledgeSourceOptions.MaxAllowedPagesPerSync)
        {
            failures.Add(
                $"{KnowledgeSourceOptions.SectionName}:{nameof(KnowledgeSourceOptions.MaxPagesPerSync)} must be between 1 and {KnowledgeSourceOptions.MaxAllowedPagesPerSync}.");
        }

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }

    private static bool IsHostPattern(string? entry)
    {
        if (string.IsNullOrWhiteSpace(entry))
        {
            return false;
        }

        var host = entry.Trim();
        if (host.StartsWith("*.", StringComparison.Ordinal))
        {
            var domain = host[2..];

            return !DataSourceHostName.IsIpAddress(domain)
                && DataSourceHostName.Name(domain) is { } name
                && name.Contains('.');
        }

        return !DataSourceHostName.IsIpAddress(host) && DataSourceHostName.Name(host) != null;
    }
}

/// <summary>
/// The regulated profile's knowledge-source host list, judged on the bound options: a switch or host list the host set in
/// code counts as one set in <c>Beacon:KnowledgeSources</c>. Registered with <c>TryAddEnumerable</c>.
/// </summary>
internal sealed class KnowledgeSourceProfileSettings(IOptions<KnowledgeSourceOptions> options) : IRegulatedProfileBoundSettings
{
    public bool? Holds(string setting)
    {
        return setting == RegulatedProfile.KnowledgeSourceAllowedHostsKey
            ? options.Value.MeetsRegulatedProfile
            : null;
    }
}
