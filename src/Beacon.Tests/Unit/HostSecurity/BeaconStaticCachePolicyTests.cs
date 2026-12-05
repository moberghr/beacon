using System.Net;
using Beacon.Api;
using Beacon.Api.Authentication;
using Beacon.Api.Security;
using Beacon.Core.Configuration;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NUnit.Framework;

namespace Beacon.Tests.Unit.HostSecurity;

/// <summary>The SPA's cache policy, written by the security headers middleware when a response starts.</summary>
[TestFixture]
public class BeaconStaticCachePolicyTests
{
    private const string Immutable = "public, max-age=31536000, immutable";

    [Test]
    public async Task HashedAsset_IsImmutable()
    {
        await using var host = await CacheHost.StartAsync();

        var response = await host.Client.GetAsync("/beacon/assets/AboutPage-kOsC3Jnu.js");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        CacheControl(response).Should().Be(Immutable);
    }

    [Test]
    public async Task HashedAsset_OnHead_IsImmutable()
    {
        await using var host = await CacheHost.StartAsync();

        using var request = new HttpRequestMessage(HttpMethod.Head, "/beacon/assets/index-DCgTDNqA.css");
        var response = await host.Client.SendAsync(request);

        CacheControl(response).Should().Be(Immutable);
    }

    [Test]
    public async Task MissingAsset_GetsNoPolicy()
    {
        await using var host = await CacheHost.StartAsync();

        var response = await host.Client.GetAsync("/beacon/assets/Gone-AbCd1234.js");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        CacheControl(response).Should().BeNull();
    }

    [TestCase("/beacon/assets/document.pdf")]
    [TestCase("/beacon/assets/plain.js")]
    [TestCase("/beacon/assets/sub/AboutPage-kOsC3Jnu.js")]
    public async Task AssetWithoutAContentHash_GetsNoPolicy(string path)
    {
        await using var host = await CacheHost.StartAsync();

        var response = await host.Client.GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        CacheControl(response).Should().BeNull();
    }

    [TestCase("/beacon/queries/5")]
    [TestCase("/beacon/index.html")]
    [TestCase("/beacon")]
    public async Task HtmlPage_IsRevalidated(string path)
    {
        await using var host = await CacheHost.StartAsync();

        var response = await host.Client.GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
        CacheControl(response).Should().Be("no-cache, private");
    }

    [Test]
    public async Task ResponseWithItsOwnCacheControl_KeepsIt()
    {
        await using var host = await CacheHost.StartAsync();

        var asset = await host.Client.GetAsync("/beacon/assets/Own-AbCd1234.js");
        var page = await host.Client.GetAsync("/beacon/own-page");

        CacheControl(asset).Should().Be("max-age=60");
        CacheControl(page).Should().Be("max-age=5, private");
    }

    [Test]
    public async Task BeaconApiResponse_GetsNoPolicy()
    {
        await using var host = await CacheHost.StartAsync();

        var json = await host.Client.GetAsync("/beacon/api/data");
        var html = await host.Client.GetAsync("/beacon/api/html");

        CacheControl(json).Should().BeNull();
        CacheControl(html).Should().BeNull();
    }

    [Test]
    public async Task EmbedRoute_KeepsNoStore()
    {
        await using var host = await CacheHost.StartAsync();

        var response = await host.Client.GetAsync("/beacon/embed/abc");

        CacheControl(response).Should().Be("no-store");
    }

    [Test]
    public async Task NonBeaconPath_IsUntouched()
    {
        await using var host = await CacheHost.StartAsync();

        var asset = await host.Client.GetAsync("/assets/AboutPage-kOsC3Jnu.js");
        var page = await host.Client.GetAsync("/home");
        var additional = await host.Client.GetAsync("/warp/jobs");

        CacheControl(asset).Should().BeNull();
        CacheControl(page).Should().BeNull();
        CacheControl(additional).Should().BeNull();
    }

    [Test]
    public async Task PostRequest_GetsNoPolicy()
    {
        await using var host = await CacheHost.StartAsync();

        var response = await host.Client.PostAsync("/beacon/assets/AboutPage-kOsC3Jnu.js", null);

        CacheControl(response).Should().BeNull();
    }

    [Test]
    public async Task PathBase_IsRespected()
    {
        await using var host = await CacheHost.StartAsync("/host");

        var asset = await host.Client.GetAsync("/host/beacon/assets/AboutPage-kOsC3Jnu.js");
        var page = await host.Client.GetAsync("/host/beacon/queries");
        var hostAsset = await host.Client.GetAsync("/host/assets/AboutPage-kOsC3Jnu.js");

        CacheControl(asset).Should().Be(Immutable);
        CacheControl(page).Should().Be("no-cache, private");
        CacheControl(hostAsset).Should().BeNull();
    }

    [Test]
    public void Revalidation_CarriesThePolicy()
    {
        IHeaderDictionary asset = new HeaderDictionary();
        IHeaderDictionary page = new HeaderDictionary { ["Content-Type"] = "text/html" };

        BeaconStaticCachePolicy.Apply(asset, StatusCodes.Status304NotModified, BeaconStaticCachePolicy.Kind.Asset);
        BeaconStaticCachePolicy.Apply(page, StatusCodes.Status304NotModified, BeaconStaticCachePolicy.Kind.Page);

        asset.CacheControl.ToString().Should().Be(BeaconStaticCachePolicy.ImmutableAsset);
        page.CacheControl.ToString().Should().Be(BeaconStaticCachePolicy.RevalidatePage);
    }

    private static string? CacheControl(HttpResponseMessage response)
    {
        return response.Headers.TryGetValues("Cache-Control", out var values)
            ? string.Join(",", values)
            : null;
    }

    private sealed class CacheHost : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private CacheHost(WebApplication app)
        {
            _app = app;
            Client = app.GetTestClient();
        }

        public HttpClient Client { get; }

        public static async Task<CacheHost> StartAsync(string? pathBase = null)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Beacon:Authentication:AdditionalPaths:0"] = "/warp" });
            builder.Services.AddOptions<AuthenticationPathOptions>()
                .Bind(builder.Configuration.GetSection(AuthenticationPathOptions.SectionName));
            builder.Services.AddSingleton<AuthenticationPathPrefixes>();
            builder.Services.AddBeaconApiServices(x => x.Realtime = false);

            var app = builder.Build();
            if (pathBase != null)
            {
                app.UsePathBase(pathBase);
            }

            app.UseRouting();
            app.UseBeaconSecurityHeaders();

            app.MapGet("/beacon/assets/Own-AbCd1234.js", (HttpContext context) =>
            {
                context.Response.Headers.CacheControl = "max-age=60";
                return Results.Content("//", "text/javascript");
            });
            app.MapGet("/beacon/own-page", (HttpContext context) =>
            {
                context.Response.Headers.CacheControl = "private, max-age=5";
                return Results.Content("<!doctype html>", "text/html");
            });
            app.MapMethods("/beacon/assets/{file}", ["GET", "HEAD", "POST"], (string file) =>
                file.StartsWith("Gone", StringComparison.Ordinal)
                    ? Results.NotFound()
                    : Results.Content("//", "text/javascript"));
            app.MapGet("/beacon/assets/sub/{file}", () => Results.Content("//", "text/javascript"));
            app.MapGet("/assets/{file}", () => Results.Content("//", "text/javascript"));
            app.MapGet("/beacon/api/data", () => Results.Json(new { ok = true }));
            app.MapGet("/beacon/api/html", () => Results.Content("<!doctype html>", "text/html"));
            app.MapGet("/beacon/embed/{id}", (HttpContext context) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return Results.Content("<!doctype html>", "text/html");
            });
            app.MapGet("/home", () => Results.Content("<!doctype html>", "text/html"));
            app.MapGet("/warp/{**page}", () => Results.Content("<!doctype html>", "text/html"));
            app.MapGet("/beacon", () => Results.Content("<!doctype html>", "text/html"));
            app.MapGet("/beacon/{**page}", () => Results.Content("<!doctype html>", "text/html"));

            await app.StartAsync();

            return new CacheHost(app);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.DisposeAsync();
        }
    }
}
