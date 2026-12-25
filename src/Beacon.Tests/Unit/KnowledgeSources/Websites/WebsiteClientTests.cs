using System.Net;
using Beacon.Core.KnowledgeSources.Websites;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using NUnit.Framework;

namespace Beacon.Tests.Unit.KnowledgeSources.Websites;

/// <summary>What the website client sends and follows: plain GETs without credentials, redirects on the same host only.</summary>
[TestFixture]
public class WebsiteClientTests
{
    private FakeSite _site = null!;
    private FakeTimeProvider _time = null!;

    [SetUp]
    public void SetUp()
    {
        _site = new FakeSite();
        _time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
    }

    [TearDown]
    public void TearDown() => _site.Dispose();

    [Test]
    public async Task ARequest_IsAGet_WithBeaconsNameAndNoCredentials()
    {
        _site.Page("/a", "<p>Text</p>");

        var answer = await GetAsync("/a");

        answer.IsSuccess.Should().BeTrue();
        var request = _site.Requests.Should().ContainSingle().Subject;
        request.Method.Should().Be(HttpMethod.Get);
        request.Content.Should().BeNull();
        request.Headers.UserAgent.ToString().Should().Be("BeaconDocs/1.0");
        request.Headers.Select(x => x.Key).Should().BeEquivalentTo("User-Agent", "Accept");
    }

    [Test]
    public async Task ARedirectOnTheSameHost_IsFollowed_AndTheAnswerNamesWhereItLed()
    {
        _site.Redirect("/a", "http://docs.example.com/b#x").Page("/b", "<p>Text</p>");

        var answer = await GetAsync("/a");

        answer.Address.AbsoluteUri.Should().Be(FakeSite.Origin + "/b");
        _site.Requests.Should().OnlyContain(x => x.RequestUri!.Scheme == "https");
    }

    [TestCase("https://evil.test/b")]
    [TestCase("//evil.test/b")]
    [TestCase("http://169.254.169.254/latest")]
    [TestCase("https://docs.example.com:444/b")]
    [TestCase("https://user@docs.example.com/b")]
    [TestCase("/refused", Description = "on the host, but not where the caller follows")]
    public async Task ARedirectElsewhere_IsNotRequested(string location)
    {
        _site.Redirect("/a", location);

        (await FailureAsync("/a")).Kind.Should().Be(WebsiteFailureKind.Moved);

        _site.Paths.Should().Equal("/a");
    }

    [Test]
    public async Task ARedirectLoop_Ends()
    {
        _site.Redirect("/a", "/a");

        (await FailureAsync("/a")).Kind.Should().Be(WebsiteFailureKind.Malformed);

        _site.Requests.Should().HaveCount(WebsiteClient.MaxRedirects + 1);
    }

    [Test]
    public async Task ACompressedAnswer_IsNotUnpacked()
    {
        _site.Answer("/a", () =>
        {
            var response = FakeSite.Html("x");
            response.Content.Headers.ContentEncoding.Add("gzip");

            return response;
        });

        (await FailureAsync("/a")).Kind.Should().Be(WebsiteFailureKind.Unreadable);
    }

    [Test]
    public async Task ABusySite_IsAskedAgainAfterTheWaitItNames()
    {
        var asked = 0;
        _site.Answer("/a", () =>
        {
            if (++asked > 1)
            {
                return FakeSite.Html("<p>Text</p>");
            }

            var busy = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            busy.Headers.TryAddWithoutValidation("Retry-After", "5");

            return busy;
        });

        var get = GetAsync("/a");
        _time.Advance(TimeSpan.FromSeconds(4));
        asked.Should().Be(1);
        _time.Advance(TimeSpan.FromSeconds(10));

        (await get.WaitAsync(TimeSpan.FromSeconds(5))).IsSuccess.Should().BeTrue();
        asked.Should().Be(2);
    }

    [Test]
    public async Task AFailedConnection_AndATimeout_AreToldApart_WithoutTheAddress()
    {
        _site
            .Fail("/a", new HttpRequestException(HttpRequestError.NameResolutionError, "docs.example.com"))
            .Fail("/b", new TaskCanceledException());

        var unreachable = await FailureAsync("/a");
        var timedOut = await FailureAsync("/b");

        unreachable.Kind.Should().Be(WebsiteFailureKind.Unreachable);
        unreachable.ToString().Should().NotContain("docs.example.com");
        timedOut.Kind.Should().Be(WebsiteFailureKind.TimedOut);
    }

    [Test]
    public async Task TheBody_IsReadOnlyForAMediaTypeAskedFor_AndOnlyAsFarAsAskedFor()
    {
        _site.Answer("/a", () => FakeSite.Text("0123456789", "application/pdf"));
        var client = Client();
        var request = new WebsiteRequest(new Uri(FakeSite.Origin + "/a"), TimeSpan.Zero, _ => true);

        (await client.GetAsync(request with { Reads = x => x == "text/html" }, CancellationToken.None)).Body.Should().BeNull();
        (await client.GetAsync(request with { KeepBytes = 4 }, CancellationToken.None)).Body.Should().Equal("0123"u8.ToArray());
    }

    [Test]
    public async Task Requests_ToOneHost_AreKeptApart_AndOtherHostsDoNotWait()
    {
        var pacer = new WebsiteRequestPacer(_time);
        var interval = TimeSpan.FromSeconds(2);

        await pacer.WaitAsync("a.example.com", interval, CancellationToken.None);
        var second = pacer.WaitAsync("A.example.com", interval, CancellationToken.None);
        var third = pacer.WaitAsync("a.example.com", interval, CancellationToken.None);
        var other = pacer.WaitAsync("b.example.com", interval, CancellationToken.None);

        other.IsCompleted.Should().BeTrue();
        second.IsCompleted.Should().BeFalse();
        _time.Advance(interval);
        await second.WaitAsync(TimeSpan.FromSeconds(5));
        third.IsCompleted.Should().BeFalse();
        _time.Advance(interval);
        await third.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Test]
    public async Task ACancelledWait_GivesItsTurnBack()
    {
        var pacer = new WebsiteRequestPacer(_time);
        var interval = TimeSpan.FromSeconds(10);
        await pacer.WaitAsync("a.example.com", interval, CancellationToken.None);
        using var cancellation = new CancellationTokenSource();
        var cancelled = pacer.WaitAsync("a.example.com", interval, cancellation.Token);
        await cancellation.CancelAsync();
        await ((Func<Task>)(() => cancelled)).Should().ThrowAsync<OperationCanceledException>();

        var next = pacer.WaitAsync("a.example.com", interval, CancellationToken.None);
        _time.Advance(interval);

        await next.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private WebsiteClient Client() => new(_site, new WebsiteRequestPacer(_time), _time);

    private Task<WebsiteAnswer> GetAsync(string path)
        => Client().GetAsync(new WebsiteRequest(new Uri(FakeSite.Origin + path), TimeSpan.Zero, x => x.AbsolutePath != "/refused"), CancellationToken.None);

    private async Task<WebsiteRequestException> FailureAsync(string path)
    {
        var get = () => GetAsync(path);

        return (await get.Should().ThrowAsync<WebsiteRequestException>()).Which;
    }
}
