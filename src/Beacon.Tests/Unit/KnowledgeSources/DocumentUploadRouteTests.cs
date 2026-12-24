using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Beacon.Api.Authentication;
using Beacon.Api.Endpoints;
using Beacon.Core.Authorization;
using Beacon.Core.BackgroundTasks;
using Beacon.Core.Configuration;
using Beacon.Core.Data.Enums;
using Beacon.Core.Handlers.KnowledgeSources;
using Beacon.Core.KnowledgeSources.Uploads;
using Beacon.Core.Models;
using Beacon.Tests.Common;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using NUnit.Framework;

namespace Beacon.Tests.Unit.KnowledgeSources;

/// <summary>
/// The upload route itself: a multipart form becomes one request, the antiforgery token is still required although the
/// framework's own form check is off, a body over the limit is refused, no part of the file is written to disk, and a
/// refusal carries its code.
/// </summary>
[TestFixture]
public class DocumentUploadRouteTests
{
    private const string Route = "/beacon/api/upload-sources/3/uploads";

    private Mock<IMediator> _mediator = null!;

    [SetUp]
    public void SetUp()
    {
        _mediator = new Mock<IMediator>();
        _mediator
            .Setup(x => x.Send(It.IsAny<UploadDocumentCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BackgroundTaskTicket(51, "job-51", BackgroundTaskState.Queued));
    }

    [TestCase(null, false)]
    [TestCase("true", true)]
    public async Task AMultipartForm_BecomesOneRequest_AndAnswersWithItsTask(string? replace, bool expected)
    {
        await using var app = await StartAsync();

        using var response = await SendAsync(app, Form("terms.md", "# Terms", replace));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        response.Headers.Location!.ToString().Should().Be($"{Route}/51");
        var sent = _mediator.Invocations.Select(x => x.Arguments[0]).OfType<UploadDocumentCommand>().Should().ContainSingle().Subject;
        (sent.KnowledgeSourceId, sent.FileName, Encoding.UTF8.GetString(sent.File), sent.Replace).Should().Be((3, "terms.md", "# Terms", expected));
    }

    [Test]
    public async Task WithoutTheAntiforgeryToken_NothingIsSent()
    {
        await using var app = await StartAsync();

        using var response = await SendAsync(app, Form("terms.md", "# Terms"), token: false);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _mediator.Invocations.Should().BeEmpty();
    }

    [Test]
    public async Task ARefusal_CarriesItsCode()
    {
        _mediator
            .Setup(x => x.Send(It.IsAny<UploadDocumentCommand>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new BeaconConflictException("Exists.", DocumentUploadCodes.DocumentExists));
        await using var app = await StartAsync();

        using var response = await SendAsync(app, Form("terms.md", "# Terms"));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("code").GetString().Should().Be("document_exists");
        problem.RootElement.GetProperty("title").GetString().Should().Be("Exists.");
    }

    // The form's own limit; Beacon's request limits middleware reads the same number from the route's metadata.
    [Test]
    public async Task ABodyOverTheLimit_IsRefused_AndALargeOneIsNeverWrittenToDisk()
    {
        var temporary = Directory.CreateTempSubdirectory("beacon-upload-");
        var before = Environment.GetEnvironmentVariable("ASPNETCORE_TEMP");
        Environment.SetEnvironmentVariable("ASPNETCORE_TEMP", temporary.FullName);
        try
        {
            var filesSeen = -1;
            _mediator
                .Setup(x => x.Send(It.IsAny<UploadDocumentCommand>(), It.IsAny<CancellationToken>()))
                .Callback(() => filesSeen = temporary.GetFiles().Length)
                .ReturnsAsync(new BackgroundTaskTicket(51, "job-51", BackgroundTaskState.Queued));
            await using var app = await StartAsync(maxFileBytes: 1024 * 1024);

            using var accepted = await SendAsync(app, Form("a.md", new string('a', 1024 * 1024)));
            using var refused = await SendAsync(app, Form("a.md", new string('a', 1200 * 1024)));

            accepted.StatusCode.Should().Be(HttpStatusCode.Accepted);
            filesSeen.Should().Be(0);
            ((int)refused.StatusCode).Should().BeInRange(400, 499);
            _mediator.Invocations.Should().ContainSingle();
            ((IEndpointRouteBuilder)app).DataSources
                .SelectMany(x => x.Endpoints)
                .Select(x => x.Metadata.GetMetadata<BeaconRequestBodyLimitMetadata>())
                .OfType<BeaconRequestBodyLimitMetadata>()
                .Should().ContainSingle().Which.MaxBytes.Should().Be((1024 * 1024) + (64 * 1024));
        }
        finally
        {
            Environment.SetEnvironmentVariable("ASPNETCORE_TEMP", before);
            temporary.Delete(recursive: true);
        }
    }

    private static MultipartFormDataContent Form(string fileName, string text, string? replace = null)
    {
        var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes(text)), "file", fileName } };
        if (replace != null)
        {
            form.Add(new StringContent(replace), "replace");
        }

        return form;
    }

    private static async Task<HttpResponseMessage> SendAsync(WebApplication app, HttpContent content, bool token = true)
    {
        var client = app.GetTestClient();
        using var message = new HttpRequestMessage(HttpMethod.Post, Route) { Content = content };
        if (token)
        {
            using var issued = await client.GetAsync("/token");
            message.Headers.Add(AntiforgeryEndpointFilter.SpaHeaderName, await issued.Content.ReadAsStringAsync());
            message.Headers.Add("Cookie", issued.Headers.GetValues("Set-Cookie").Select(x => x.Split(';')[0]));
        }

        return await client.SendAsync(message);
    }

    private async Task<WebApplication> StartAsync(int maxFileBytes = 1024 * 1024)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddRouting();
        builder.Services.AddAntiforgery();
        builder.Services.AddBeaconApiAuthorization();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddSingleton<IBeaconRequestPrincipal>(x => TestRequestPrincipal.Of(x.GetRequiredService<IHttpContextAccessor>()));
        builder.Services.AddSingleton(_mediator.Object);
        builder.Services.AddSingleton(TestPermissions.Holding(BeaconPermissions.DataSourceAdmin));
        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "ext-ada"), new Claim(ClaimTypes.Name, "ada"), new Claim(ClaimTypes.Role, "Admin")], "Test"));
            await next(context);
        });
        app.UseRouting();
        app.UseAuthorization();
        // As in the sample host: the middleware that would check a form unless the route opts out.
        app.UseAntiforgery();
        app.MapGet("/token", (HttpContext context, IAntiforgery antiforgery) => antiforgery.GetAndStoreTokens(context).RequestToken);
        app.MapGroup("/beacon/api")
            .AddEndpointFilter<BeaconAccessExceptionEndpointFilter>()
            .AddEndpointFilter<AntiforgeryEndpointFilter>()
            .MapKnowledgeSourcesEndpoints(new KnowledgeSourceOptions { Upload = { Enabled = true, MaxFileBytes = maxFileBytes } });
        await app.StartAsync();

        return app;
    }
}
