using Beacon.Core.KnowledgeSources;
using Beacon.Core.Notifications;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Beacon.Core.Http;

/// <summary>
/// The named <see cref="IHttpClientFactory"/> clients for Beacon's outbound calls that carry credentials or read
/// third-party documents: the JWKS fetch, Databricks, GitHub, and Confluence and websites (knowledge sources). None follows redirects (a
/// redirect would carry the credential header to wherever the response points), none keeps cookies, and each has its own
/// timeout. The JWKS, Databricks, Confluence and website clients also cap the response body, and the last three
/// give up connecting after <see cref="DatabricksConnectTimeout"/> and connect only to an address the data-source
/// address rules allow (<see cref="DataSourceOutboundAddresses"/>), judged on the addresses the host resolves to when it
/// connects. Their request logging is removed: the Databricks client's request URIs name the workspace host, warehouse
/// paths and statement ids, the Confluence client's the site, spaces and page ids, the website client's its pages. The
/// website client answers a redirect as it is: <see cref="KnowledgeSources.Websites.WebsiteClient"/> follows one on the same host.
/// </summary>
public static class BeaconHttpClients
{
    public const string Jwks = "Beacon.Jwks";

    public const string Databricks = "Beacon.Databricks";

    public const string GitHub = "GitHub";

    /// <summary>The knowledge-source client for Confluence Cloud sites.</summary>
    public const string Confluence = "Beacon.Confluence";

    /// <summary>The knowledge-source client for public websites.</summary>
    public const string Website = "Beacon.Website";

    public const long JwksMaxResponseBytes = 256 * 1024;

    public const long DatabricksMaxResponseBytes = 32 * 1024 * 1024;

    public const long ConfluenceMaxResponseBytes = 8 * 1024 * 1024;

    public const long WebsiteMaxResponseBytes = 8 * 1024 * 1024;

    public static readonly TimeSpan JwksTimeout = TimeSpan.FromSeconds(10);

    public static readonly TimeSpan GitHubTimeout = TimeSpan.FromSeconds(60);

    /// <summary>The Confluence client's timeout for one call, and the ceiling for reading its body.</summary>
    public static readonly TimeSpan ConfluenceTimeout = TimeSpan.FromSeconds(60);

    /// <summary>The website client's timeout for one call, and the ceiling for reading its body.</summary>
    public static readonly TimeSpan WebsiteTimeout = TimeSpan.FromSeconds(30);

    // A Databricks call sets its own timeout from the data source's query timeout; this is the ceiling for reading a body.
    private static readonly TimeSpan DatabricksReadTimeout = TimeSpan.FromMinutes(16);

    /// <summary>
    /// How long the Databricks client tries to connect (every address the host resolves to, in turn) before it gives up,
    /// as the REST API connector's client does.
    /// </summary>
    internal static readonly TimeSpan DatabricksConnectTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Registers the named clients. Safe to call more than once.</summary>
    public static IServiceCollection AddBeaconOutboundHttpClients(this IServiceCollection services)
    {
        if (services.Any(x => x.ServiceType == typeof(OutboundClientsMarker)))
        {
            return services;
        }

        services.TryAddSingleton<OutboundClientsMarker>();

        services
            .AddHttpClient(Jwks)
            .ConfigureHttpClient(x => x.Timeout = JwksTimeout)
            .ConfigurePrimaryHttpMessageHandler(CreatePrimaryHandler)
            .AddHttpMessageHandler(() => new RedirectRefusalHandler())
            .AddHttpMessageHandler(() => new ResponseSizeLimitHandler(JwksMaxResponseBytes, JwksTimeout));

        services
            .AddHttpClient(Databricks)
            .ConfigurePrimaryHttpMessageHandler(x => CreateDataSourceHandler(DataSourceOutboundAddresses.Guard(x)))
            .AddHttpMessageHandler(x => DataSourceOutboundAddresses.CheckHandler(DataSourceOutboundAddresses.Guard(x)))
            .AddHttpMessageHandler(() => new ResponseSizeLimitHandler(DatabricksMaxResponseBytes, DatabricksReadTimeout))
            .RemoveAllLoggers();

        // A refused address is the knowledge source's own error; a redirect (a sign-in page, a moved site) fails clearly.
        services
            .AddHttpClient(Confluence)
            .ConfigureHttpClient(x => x.Timeout = ConfluenceTimeout)
            .ConfigurePrimaryHttpMessageHandler(x => CreateDataSourceHandler(DataSourceOutboundAddresses.Guard(x)))
            .AddHttpMessageHandler(x => new OutboundAddressCheckHandler(DataSourceOutboundAddresses.Guard(x), KnowledgeSourceHostPolicy.AddressRefused))
            .AddHttpMessageHandler(() => new RedirectRefusalHandler())
            .AddHttpMessageHandler(() => new ResponseSizeLimitHandler(ConfluenceMaxResponseBytes, ConfluenceTimeout))
            .RemoveAllLoggers();

        services
            .AddHttpClient(Website)
            .ConfigureHttpClient(x => x.Timeout = WebsiteTimeout)
            .ConfigurePrimaryHttpMessageHandler(x => CreateDataSourceHandler(DataSourceOutboundAddresses.Guard(x)))
            .AddHttpMessageHandler(x => new OutboundAddressCheckHandler(DataSourceOutboundAddresses.Guard(x), KnowledgeSourceHostPolicy.AddressRefused))
            .AddHttpMessageHandler(() => new ResponseSizeLimitHandler(WebsiteMaxResponseBytes, WebsiteTimeout))
            .RemoveAllLoggers();

        // GitHub reads are bounded per call (tree, file) by the scanner's own limits.
        services
            .AddHttpClient(GitHub)
            .ConfigureHttpClient(x => x.Timeout = GitHubTimeout)
            .ConfigurePrimaryHttpMessageHandler(CreatePrimaryHandler)
            .AddHttpMessageHandler(() => new RedirectRefusalHandler());

        return services;
    }

    internal static SocketsHttpHandler CreatePrimaryHandler()
    {
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };
    }

    internal static SocketsHttpHandler CreateDataSourceHandler(OutboundAddressGuard guard)
    {
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ConnectTimeout = DatabricksConnectTimeout,
            ConnectCallback = guard.ConnectAsync,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };
    }

    private sealed class OutboundClientsMarker;
}
