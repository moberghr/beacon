using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Beacon.Api.Authentication;
using Beacon.Api.Endpoints;
using Beacon.Core.Authorization;
using Beacon.Core.Authorization.ProjectAccess;
using Beacon.Core.BackgroundTasks;
using Beacon.Core.Configuration;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.Handlers.KnowledgeSources;
using Beacon.Core.KnowledgeSources.Uploads;
using Beacon.Core.Models;
using Beacon.Tests.Common;
using Beacon.Tests.Unit.HostDocs;
using FluentAssertions;
using Warp.Core.Handlers;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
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
    private DocsStore _store = null!;
    private FakeTimeProvider _time = null!;
    private ProjectAccessScope _scope = null!;
    private int _bodiesRead;

    [SetUp]
    public void SetUp()
    {
        _bodiesRead = 0;
        _store = new DocsStore();
        _store.ListFor<ProjectKnowledgeSource>().Add(Source(KnowledgeSourceType.Upload));
        _time = new FakeTimeProvider();
        _scope = ScopeAs(ProjectRole.ProjectAdmin);
        _mediator = new Mock<IMediator>();
        _mediator
            .Setup(x => x.Send(It.IsAny<UploadDocumentCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BackgroundTaskTicket(51, "job-51", BackgroundTaskState.Queued));
    }

    [TestCase(null, null, false, null)]
    [TestCase("true", "2", true, DocumentAudience.Public)]
    public async Task AMultipartForm_BecomesOneRequest_AndAnswersWithItsTask(string? replace, string? audience, bool expected, DocumentAudience? expectedAudience)
    {
        await using var app = await StartAsync();

        using var response = await SendAsync(app, Form("terms.md", "# Terms", replace, audience));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        response.Headers.Location!.ToString().Should().Be($"{Route}/51");
        var sent = _mediator.Invocations.Select(x => x.Arguments[0]).OfType<UploadDocumentCommand>().Should().ContainSingle().Subject;
        (sent.KnowledgeSourceId, sent.FileName, Encoding.UTF8.GetString(sent.File), sent.Replace, sent.ExpectedAudience).Should().Be((3, "terms.md", "# Terms", expected, expectedAudience));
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

    // Nothing of a request a filter refuses is read: its file would lie in memory for nothing.
    [Test]
    public async Task ARequestAFilterRefuses_IsNeverRead()
    {
        await using var app = await StartAsync();

        using var response = await SendAsync(app, Form("a.md", new string('a', 900 * 1024)), token: false);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _bodiesRead.Should().Be(0);
    }

    [Test]
    public async Task MoreUploadsAtOnceThanSlots_AreRefusedUnread_AndASlotIsFreeAgainAfterwards()
    {
        var arrived = new SemaphoreSlim(0);
        var finish = new TaskCompletionSource();
        _mediator
            .Setup(x => x.Send(It.IsAny<UploadDocumentCommand>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                arrived.Release();
                await finish.Task;

                return new BackgroundTaskTicket(51, "job-51", BackgroundTaskState.Queued);
            });
        await using var app = await StartAsync();
        var running = Enumerable.Range(0, DocumentUploadForm.MaxConcurrentUploads)
            .Select(x => SendAsync(app, Form($"{x}.md", "text")))
            .ToList();
        for (var i = 0; i < running.Count; i++)
        {
            (await arrived.WaitAsync(TimeSpan.FromSeconds(30))).Should().BeTrue();
        }

        var readBefore = _bodiesRead;
        using var refused = await SendAsync(app, Form("extra.md", "text"));

        refused.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        readBefore.Should().Be(DocumentUploadForm.MaxConcurrentUploads);
        _bodiesRead.Should().Be(readBefore);
        finish.SetResult();
        (await Task.WhenAll(running)).Should().OnlyContain(x => x.StatusCode == HttpStatusCode.Accepted);

        // Released however a request ends: more refused ones than there are slots do not use them up.
        _mediator.Setup(x => x.Send(It.IsAny<UploadDocumentCommand>(), It.IsAny<CancellationToken>())).ThrowsAsync(new BeaconConflictException("Exists."));
        for (var i = 0; i <= DocumentUploadForm.MaxConcurrentUploads; i++)
        {
            using var conflict = await SendAsync(app, Form("a.md", "text"));
            conflict.StatusCode.Should().Be(HttpStatusCode.Conflict);
        }
    }

    // Asked before the file is read and before a slot is taken: a refused request holds neither.
    [TestCase(null, false, false, HttpStatusCode.NotFound)]
    [TestCase(KnowledgeSourceType.Push, false, false, HttpStatusCode.NotFound)]
    [TestCase(KnowledgeSourceType.Upload, true, false, HttpStatusCode.Conflict)]
    [TestCase(KnowledgeSourceType.Upload, false, true, HttpStatusCode.Forbidden)]
    public async Task ASourceTheCallerCannotUploadTo_IsRefusedUnread(KnowledgeSourceType? type, bool disabled, bool asEditor, HttpStatusCode expected)
    {
        var sources = _store.ListFor<ProjectKnowledgeSource>();
        sources.Clear();
        if (type != null)
        {
            sources.Add(Source(type.Value, disabled));
        }

        _scope = ScopeAs(asEditor ? ProjectRole.Editor : ProjectRole.ProjectAdmin);
        await using var app = await StartAsync();

        using var response = await SendAsync(app, Form("a.md", "text"));

        response.StatusCode.Should().Be(expected);
        _bodiesRead.Should().Be(0);
        _mediator.Invocations.Should().BeEmpty();
    }

    // Whatever the host's request timeout, 0 (none) included.
    [Test]
    public async Task ABodyThatNeverEnds_IsGivenUp_AndItsSlotIsFreeAgain()
    {
        await using var app = await StartAsync();
        var stalled = Enumerable.Range(0, DocumentUploadForm.MaxConcurrentUploads)
            .Select(_ => SendAsync(app, new StalledForm()))
            .ToList();
        await WaitUntilAsync(() => _bodiesRead == DocumentUploadForm.MaxConcurrentUploads);

        _time.Advance(DocumentUploadForm.ReadTimeout + TimeSpan.FromSeconds(1));

        foreach (var request in stalled)
        {
            await ((Func<Task>)(() => request.WaitAsync(TimeSpan.FromSeconds(30)))).Should().ThrowAsync<OperationCanceledException>("the connection is closed");
        }

        using var next = await SendAsync(app, Form("a.md", "text"));
        next.StatusCode.Should().Be(HttpStatusCode.Accepted);
    }

    [Test]
    public async Task ABodyThatIsNoUpload_IsRefused()
    {
        await using var app = await StartAsync();

        using var json = await SendAsync(app, new StringContent("{}", Encoding.UTF8, "application/json"));
        using var noFile = await SendAsync(app, new MultipartFormDataContent { { new StringContent("true"), "replace" } });
        using var badAudience = await SendAsync(app, Form("a.md", "text", audience: "everyone"));
        using var badFlag = await SendAsync(app, Form("a.md", "text", "maybe"));

        json.StatusCode.Should().Be(HttpStatusCode.UnsupportedMediaType);
        noFile.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        badAudience.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        badFlag.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _mediator.Invocations.Should().BeEmpty();
    }

    private static ProjectKnowledgeSource Source(KnowledgeSourceType type, bool disabled = false)
        => new() { Id = 3, ProjectId = 7, Type = type, Name = "Files", DisabledTime = disabled ? DateTime.UtcNow : null };

    private static ProjectAccessScope ScopeAs(ProjectRole role)
        => TestProjectAccess.Scope(new Dictionary<int, ProjectRole> { [7] = role }, includesOpen: false, notOpen: []);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 3000 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        condition().Should().BeTrue();
    }

    private static MultipartFormDataContent Form(string fileName, string text, string? replace = null, string? audience = null)
    {
        var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes(text)), "file", fileName } };
        if (replace != null)
        {
            form.Add(new StringContent(replace), "replace");
        }

        if (audience != null)
        {
            form.Add(new StringContent(audience), "expectedAudience");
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
        builder.Services.AddSingleton<TimeProvider>(_time);
        builder.Services.AddScoped(_ => new UploadRequestCheck(TestProjectAccess.Authorizer(_scope, factory: _store.Factory().Object), _store.Factory().Object));
        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "ext-ada"), new Claim(ClaimTypes.Name, "ada"), new Claim(ClaimTypes.Role, "Admin")], "Test"));
            context.Request.Body = new WatchedBody(context.Request.Body, () => Interlocked.Increment(ref _bodiesRead));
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

    // A form whose sender stops in the middle and keeps the connection.
    private sealed class StalledForm : HttpContent
    {
        public StalledForm()
        {
            Headers.TryAddWithoutValidation("Content-Type", "multipart/form-data; boundary=x");
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            await stream.WriteAsync("--x\r\n"u8.ToArray(), cancellationToken);
            await stream.FlushAsync(cancellationToken);
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;

            return false;
        }
    }

    // Says once that something started to read the request's body.
    private sealed class WatchedBody(Stream inner, Action onFirstRead) : Stream
    {
        private bool _read;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_read)
            {
                _read = true;
                onFirstRead();
            }

            return inner.ReadAsync(buffer, cancellationToken);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
