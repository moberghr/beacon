using Microsoft.Extensions.Options;
using Beacon.Core.Configuration;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Http;
using Beacon.Core.Models;
using Beacon.Core.Services.Providers;

namespace Beacon.Core.KnowledgeSources;

/// <summary>
/// Judges a knowledge source's site URL before it is stored or connected to: refused while <c>Beacon:KnowledgeSources:Enabled</c>
/// is off; otherwise it must be an absolute https URL on the default port, without user name, password, query or
/// fragment, whose host is an ASCII host name (never an IP address) listed in <c>Beacon:KnowledgeSources:AllowedHosts</c>
/// when that list is set, and whose path holds only plain segments. A refusal is a <see cref="KnowledgeSourceRefusedException"/>
/// naming the rule, never the URL, host or any other value.
/// </summary>
internal interface IKnowledgeSourceHostPolicy
{
    /// <summary>
    /// The site URL in the one form a client may call (https, lower-case host without a trailing dot, the path without a
    /// trailing slash), or a <see cref="KnowledgeSourceRefusedException"/> naming the rule it breaks.
    /// </summary>
    Uri EnsureAllowed(string? siteUrl);

    /// <summary>
    /// The start address or sitemap of a public website, by the same rules under the lock of its own type
    /// (<c>Beacon:KnowledgeSources:Website:Enabled</c>). Keeps a trailing slash, which on a website can name another page.
    /// </summary>
    Uri EnsureWebsiteAllowed(string? address);
}

internal sealed class KnowledgeSourceHostPolicy(IOptions<KnowledgeSourceOptions> options) : IKnowledgeSourceHostPolicy
{
    internal const string DisabledMessage =
        $"Knowledge sources are turned off in this deployment ({KnowledgeSourceOptions.SectionName}:{nameof(KnowledgeSourceOptions.Enabled)} is false).";

    internal const string PushDisabledMessage =
        $"Pushing documents is turned off in this deployment ({KnowledgeSourceOptions.SectionName}:{nameof(KnowledgeSourceOptions.Push)}:{nameof(KnowledgeSourcePushOptions.Enabled)} is false).";

    internal const string QuestionAnswersDisabledMessage =
        $"Questions and answers are turned off in this deployment ({KnowledgeSourceOptions.SectionName}:{nameof(KnowledgeSourceOptions.QuestionAnswers)}:{nameof(KnowledgeSourceQuestionAnswerOptions.Enabled)} is false).";

    internal const string UploadDisabledMessage =
        $"Uploading documents is turned off in this deployment ({KnowledgeSourceOptions.SectionName}:{nameof(KnowledgeSourceOptions.Upload)}:{nameof(KnowledgeSourceUploadOptions.Enabled)} is false).";

    internal const string SuggestionsDisabledMessage =
        $"Knowledge suggestions are turned off in this deployment ({KnowledgeSourceOptions.SectionName}:{nameof(KnowledgeSourceOptions.Suggestions)}:{nameof(KnowledgeSourceSuggestionOptions.Enabled)} is false).";

    internal const string WebsiteDisabledMessage =
        $"Reading websites is turned off in this deployment ({KnowledgeSourceOptions.SectionName}:{nameof(KnowledgeSourceOptions.Website)}:{nameof(KnowledgeSourceWebsiteOptions.Enabled)} is false).";

    internal const string RequiredMessage = "A site URL is required.";

    internal const string TooLongMessage = "The site URL is too long.";

    internal const string NotAbsoluteHttpsMessage = "The site URL must be an absolute https URL.";

    internal const string UserInfoMessage = "The site URL must not carry a user name or password; enter the account e-mail and API token as the credentials.";

    internal const string WebsiteUserInfoMessage = "The address must not carry a user name or password: only public pages are read.";

    internal const string PortMessage = "The site URL must use the default https port.";

    internal const string QueryMessage = "The site URL must not carry a query or fragment.";

    internal const string PathMessage = "The site URL's path may hold only letters, digits and the characters - _ . ~ /.";

    internal const string HostNameMessage = "The site URL must name its host by an ASCII host name (an internationalised name in its xn-- form), not an IP address.";

    internal const string NotListedMessage =
        $"The site's host is not listed in {KnowledgeSourceOptions.SectionName}:{nameof(KnowledgeSourceOptions.AllowedHosts)}. Use a listed site, or ask the operator to add it.";

    private const string AllowLoopbackKey = $"{DataSourceOutboundOptions.SectionName}:{nameof(DataSourceOutboundOptions.AllowLoopback)}";

    private const string AllowPrivateNetworksKey = $"{DataSourceOutboundOptions.SectionName}:{nameof(DataSourceOutboundOptions.AllowPrivateNetworks)}";

    // The host a stored or allowed site URL names; null for one that cannot be read, which never matches.
    internal static string? HostOf(string siteUrl)
    {
        return Uri.TryCreate(siteUrl, UriKind.Absolute, out var uri)
            ? uri.Host.ToLowerInvariant()
            : null;
    }

    public Uri EnsureAllowed(string? siteUrl)
    {
        if (!options.Value.Enabled)
        {
            throw new KnowledgeSourceRefusedException(DisabledMessage);
        }

        var (host, path) = Judge(siteUrl, UserInfoMessage);

        return new Uri($"https://{host}{path.TrimEnd('/')}", UriKind.Absolute);
    }

    public Uri EnsureWebsiteAllowed(string? address)
    {
        if (!options.Value.Website.Enabled)
        {
            throw new KnowledgeSourceRefusedException(WebsiteDisabledMessage);
        }

        var (host, path) = Judge(address, WebsiteUserInfoMessage);

        return new Uri($"https://{host}{path}", UriKind.Absolute);
    }

    /// <summary>
    /// The knowledge-source client's refusal of an address its connect-time guard does not reach (the outbound address
    /// rules of <c>Beacon:DataSources:Outbound</c>), naming the rule and never the address, host or URL.
    /// </summary>
    internal static KnowledgeSourceRefusedException AddressRefused(OutboundAddressRefusal refusal)
    {
        return new KnowledgeSourceRefusedException(refusal switch
        {
            OutboundAddressRefusal.Loopback =>
                $"The knowledge source's site resolves to a loopback address, which outbound connections do not reach while {AllowLoopbackKey} is false.",
            OutboundAddressRefusal.PrivateNetwork =>
                $"The knowledge source's site resolves to a private network address, which outbound connections do not reach while {AllowPrivateNetworksKey} is false.",
            OutboundAddressRefusal.LinkLocal =>
                "The knowledge source's site resolves to a link-local or cloud metadata address, which outbound connections never reach.",
            _ =>
                "The knowledge source's site resolves to an unspecified, multicast or reserved address, which outbound connections never reach.",
        });
    }

    // The host and path of an address that breaks no rule.
    private (string Host, string Path) Judge(string? address, string userInfoMessage)
    {
        var allowedHosts = options.Value.AllowedHosts;
        var text = address?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            throw new KnowledgeSourceRefusedException(RequiredMessage);
        }

        if (text.Length > ProjectKnowledgeSource.MaxBaseUrlLength)
        {
            throw new KnowledgeSourceRefusedException(TooLongMessage);
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new KnowledgeSourceRefusedException(NotAbsoluteHttpsMessage);
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new KnowledgeSourceRefusedException(userInfoMessage);
        }

        if (!uri.IsDefaultPort)
        {
            throw new KnowledgeSourceRefusedException(PortMessage);
        }

        if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new KnowledgeSourceRefusedException(QueryMessage);
        }

        var host = DataSourceHostName.IsIpAddress(uri.Host) ? null : DataSourceHostName.Name(uri.Host);
        if (host == null)
        {
            throw new KnowledgeSourceRefusedException(HostNameMessage);
        }

        if (!IsPlainPath(uri.AbsolutePath.TrimEnd('/')))
        {
            throw new KnowledgeSourceRefusedException(PathMessage);
        }

        if (allowedHosts.Count > 0 && !DataSourceConnectionOptionCheck.IsAllowed(host, allowedHosts))
        {
            throw new KnowledgeSourceRefusedException(NotListedMessage);
        }

        return (host, uri.AbsolutePath);
    }

    // Segments of ASCII letters, digits and - _ . ~ only, none of them "." or "..": nothing escaped, nothing that walks up.
    private static bool IsPlainPath(string path)
    {
        foreach (var character in path)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_' or '.' or '~' or '/'))
            {
                return false;
            }
        }

        return path
            .Split('/')
            .Skip(1)
            .All(x => x.Length > 0 && x != "." && x != "..");
    }
}

/// <summary>
/// A knowledge source refused: the feature is off, its site URL breaks a rule of <see cref="IKnowledgeSourceHostPolicy"/>,
/// or (at connect time) its site resolves only to addresses the outbound address rules refuse. The message names the rule
/// and the setting to change, never the URL, host, address or a credential. HTTP 400 with the message.
/// </summary>
public sealed class KnowledgeSourceRefusedException(string message) : BeaconException(message);
