using System.Net;
using System.Text;
using System.Text.Json;
using Beacon.AI.Services.GitHub;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using NUnit.Framework;

namespace Beacon.Tests.Unit;

/// <summary>
/// The GitHub client builds each request URL from escaped parts: a file path or branch holding '#', '?', '%' or a space
/// reaches the resource it names and no other, a dot segment is never sent as an owner, repository, path or branch part,
/// and every response is disposed.
/// </summary>
[TestFixture]
public class GitHubApiClientUrlTests
{
    [Test]
    public async Task GetFileContentAsync_EscapesEachPathSegment_AndTheRef()
    {
        var handler = new RecordingGitHub();
        var client = Client(handler);

        await client.GetFileContentAsync("acme", "ledger", "docs/q?#1 100%.md", "feature/x#y", null, CancellationToken.None);

        var uri = handler.Requests.Should().ContainSingle().Subject;
        uri.AbsolutePath.Should().Be("/repos/acme/ledger/contents/docs/q%3F%231%20100%25.md");
        uri.Query.Should().Be("?ref=feature%2Fx%23y");
        uri.Fragment.Should().BeEmpty();
    }

    [Test]
    public async Task GetRepositoryTreeAsync_EscapesEachSegmentOfTheBranch()
    {
        var handler = new RecordingGitHub();
        var client = Client(handler);

        await client.GetRepositoryTreeAsync("acme", "ledger", "release/1.0#rc?", null, CancellationToken.None);

        var uri = handler.Requests.Should().ContainSingle().Subject;
        uri.AbsolutePath.Should().Be("/repos/acme/ledger/git/trees/release/1.0%23rc%3F");
        uri.Query.Should().Be("?recursive=1");
    }

    [Test]
    public async Task GetDefaultBranchAsync_EscapesTheOwnerAndRepositoryNames()
    {
        var handler = new RecordingGitHub();
        var client = Client(handler);

        await client.GetDefaultBranchAsync("ac/me#x?", "le dg%er", null, CancellationToken.None);

        var uri = handler.Requests.Should().ContainSingle().Subject;
        uri.AbsolutePath.Should().Be("/repos/ac%2Fme%23x%3F/le%20dg%25er");
        uri.Query.Should().BeEmpty();
        uri.Fragment.Should().BeEmpty();
    }

    [TestCase("..", "ledger")]
    [TestCase("acme", ".")]
    [TestCase("acme", "")]
    public async Task ADotSegmentOrEmptyName_IsRefused_BeforeAnyRequest(string owner, string repo)
    {
        var handler = new RecordingGitHub();
        var client = Client(handler);

        var act = () => client.GetDefaultBranchAsync(owner, repo, null, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
        handler.Requests.Should().BeEmpty();
    }

    [TestCase("docs/../secrets.md", "main")]
    [TestCase("docs/./a.md", "main")]
    [TestCase("docs/a.md", "release/../main")]
    public async Task ADotSegmentInAPathOrBranch_IsRefused_BeforeAnyRequest(string path, string branch)
    {
        var handler = new RecordingGitHub();
        var client = Client(handler);

        var act = () => client.GetFileContentAsync("acme", "ledger", path, branch, null, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
        handler.Requests.Should().BeEmpty();
    }

    [TestCase(HttpStatusCode.OK)]
    [TestCase(HttpStatusCode.NotFound)]
    public async Task EveryResponse_IsDisposed(HttpStatusCode status)
    {
        var handler = new RecordingGitHub { Status = status };
        var client = Client(handler);

        try
        {
            await client.GetDefaultBranchAsync("acme", "ledger", null, CancellationToken.None);
            await client.GetRepositoryTreeAsync("acme", "ledger", "main", null, CancellationToken.None);
            await client.GetFileContentAsync("acme", "ledger", "a.md", "main", null, CancellationToken.None);
        }
        catch (HttpRequestException)
        {
            // A refused request still disposes its response.
        }

        handler.Contents.Should().NotBeEmpty().And.OnlyContain(x => x.Disposed);
    }

    private static GitHubApiClient Client(RecordingGitHub handler)
    {
        var clients = new Mock<IHttpClientFactory>();
        clients.Setup(x => x.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(handler, false));

        return new GitHubApiClient(clients.Object, Options.Create(new GitHubScanOptions()));
    }

    private sealed class RecordingGitHub : HttpMessageHandler
    {
        public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;

        public List<Uri> Requests { get; } = [];

        public List<TrackedContent> Contents { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            var path = request.RequestUri!.AbsolutePath;
            var json = path.Contains("/contents/", StringComparison.Ordinal)
                ? JsonSerializer.Serialize(new { content = Convert.ToBase64String(Encoding.UTF8.GetBytes("# notes")), encoding = "base64" })
                : path.Contains("/git/trees/", StringComparison.Ordinal)
                    ? JsonSerializer.Serialize(new { tree = Array.Empty<object>(), truncated = false })
                    : JsonSerializer.Serialize(new { default_branch = "main" });
            var content = new TrackedContent(json);
            Contents.Add(content);

            return Task.FromResult(new HttpResponseMessage(Status) { Content = content });
        }
    }

    private sealed class TrackedContent(string json) : HttpContent
    {
        private readonly byte[] _body = Encoding.UTF8.GetBytes(json);

        public bool Disposed { get; private set; }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(_body, 0, _body.Length);

        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new MemoryStream(_body));

        protected override bool TryComputeLength(out long length)
        {
            length = _body.Length;
            return true;
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}
