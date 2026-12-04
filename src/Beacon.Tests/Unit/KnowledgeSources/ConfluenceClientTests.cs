using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Web;
using Beacon.Core.Configuration;
using Beacon.Core.Http;
using Beacon.Core.KnowledgeSources;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using NUnit.Framework;

namespace Beacon.Tests.Unit.KnowledgeSources;

/// <summary>
/// The Confluence Cloud client against a stub handler: the documented v1 CQL search (one-day pad, validated and quoted
/// scope values, expansions), paging through same-site next links only and stopping with its reason at the page budget,
/// an off-site, repeated or empty next link; an answer over the size cap read again at half the page size, a single page
/// still too large skipped and counted; pages read by id in batches; restriction of a page or any ancestor (403 counts
/// as restricted, 404, an answer that does not say or an ancestor without a usable id as unverified, 401 and 5xx fail;
/// only a readable page carries its body; one cache per sync); 429/503 retried after Retry-After with jitter on an
/// injected clock; failures in fixed wording with the status only; connection-test codes.
/// </summary>
[TestFixture]
public class ConfluenceClientTests
{
    private const string Host = "acme.atlassian.net";
    private const string Site = "https://acme.atlassian.net/wiki";
    private const string Email = "reader@example.test";
    private const string Token = "tok-SECRET-123";

    private static readonly ConfluenceCredentials Credentials = new(Email, Token);
    private static readonly ConfluenceScope Scope = new(["ENG", "OPS"], [], null);
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private StubHandler _handler = null!;
    private RecordingTimeProvider _time = null!;

    [SetUp]
    public void SetUp()
    {
        _handler = new StubHandler();
        _time = new RecordingTimeProvider(Now);
    }

    [TearDown]
    public void TearDown()
    {
        _handler.Dispose();
    }

    [Test]
    public async Task ChangedPages_SendTheDocumentedSearch_WithTheOneDayPad_AndBasicAuthentication()
    {
        _handler.Respond = _ => Ok(Search([]));

        var listing = await Client().GetChangedPagesAsync(
            Site, Credentials, Scope, new DateTime(2026, 11, 30, 10, 15, 42, DateTimeKind.Utc), new ConfluenceRestrictionCache(), CancellationToken.None);

        listing.Pages.Should().BeEmpty();
        listing.IsComplete.Should().BeTrue();
        var request = _handler.Requests.Should().ContainSingle().Subject;
        request.Uri.Scheme.Should().Be("https");
        request.Uri.Host.Should().Be(Host);
        request.Uri.AbsolutePath.Should().Be("/wiki/rest/api/content/search");
        var query = HttpUtility.ParseQueryString(request.Uri.Query);
        query["cql"].Should().Be(
            "type = page AND space in (\"ENG\",\"OPS\") AND lastmodified >= \"2026-11-29 10:15\" ORDER BY lastmodified ASC");
        query["expand"].Should().Be(
            "body.storage,version,ancestors,metadata.labels,restrictions.read.restrictions.user,restrictions.read.restrictions.group,space");
        query["limit"].Should().Be("50");
        request.Authorization.Should().Be($"Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Email}:{Token}"))}");
        request.Accept.Should().Contain("application/json");
    }

    [Test]
    public async Task ChangedPages_OnASiteUrlWithoutWiki_StillCallTheWikiPath()
    {
        _handler.Respond = _ => Ok(Search([]));

        await Client().GetChangedPagesAsync("https://acme.atlassian.net", Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        _handler.Requests.Should().ContainSingle().Which.Uri.AbsolutePath.Should().Be("/wiki/rest/api/content/search");
    }

    [Test]
    public async Task ChangedPages_WithLabelsAndARootPage_AddThemToTheCql_AndWithoutASince_HaveNoDateClause()
    {
        _handler.Respond = _ => Ok(Search([]));
        var scope = new ConfluenceScope(["ENG"], ["runbook", "how-to"], "12345");

        await Client().GetChangedPagesAsync(Site, Credentials, scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        HttpUtility.ParseQueryString(_handler.Requests.Single().Uri.Query)["cql"].Should().Be(
            "type = page AND space in (\"ENG\") AND label in (\"runbook\",\"how-to\") AND (id = 12345 OR ancestor = 12345) ORDER BY lastmodified ASC");
    }

    private static IEnumerable<TestCaseData> InvalidScopes()
    {
        yield return new TestCaseData(new ConfluenceScope(["ENG\" OR space = \"HR"], [], null), ConfluenceClient.SpaceKeyMessage, "OR space")
            .SetName("a space key carrying CQL");
        yield return new TestCaseData(new ConfluenceScope(["EN G"], [], null), ConfluenceClient.SpaceKeyMessage, "EN G")
            .SetName("a space key with a space");
        yield return new TestCaseData(new ConfluenceScope([], [], null), ConfluenceClient.NoSpaceKeysMessage, null)
            .SetName("no space key");
        yield return new TestCaseData(new ConfluenceScope(["ENG"], ["runbook\" OR label = \"x"], null), ConfluenceClient.LabelMessage, "OR label")
            .SetName("a label with a quote");
        yield return new TestCaseData(new ConfluenceScope(["ENG"], ["back\\slash"], null), ConfluenceClient.LabelMessage, "back\\slash")
            .SetName("a label with a backslash");
        yield return new TestCaseData(new ConfluenceScope(["ENG"], ["line\nbreak"], null), ConfluenceClient.LabelMessage, "line")
            .SetName("a label with a control character");
        yield return new TestCaseData(new ConfluenceScope(["ENG"], [], "123 OR ancestor = 9"), ConfluenceClient.RootPageMessage, "ancestor = 9")
            .SetName("a root page id that is not digits");
    }

    [TestCaseSource(nameof(InvalidScopes))]
    public async Task AnInvalidScopeValue_IsRefusedNamingTheRule_NeverTheValue_BeforeAnyRequest(
        ConfluenceScope scope, string message, string? value)
    {
        var act = () => Client().GetChangedPagesAsync(Site, Credentials, scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        var refusal = (await act.Should().ThrowExactlyAsync<KnowledgeSourceRefusedException>()).Which;
        refusal.Message.Should().Be(message);
        if (value != null)
        {
            refusal.Message.Should().NotContain(value);
        }

        _handler.Requests.Should().BeEmpty();
    }

    [Test]
    public async Task ASiteThePolicyRefuses_IsRefusedBeforeAnyRequest()
    {
        var plain = () => Client().GetChangedPagesAsync("http://acme.atlassian.net/wiki", Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);
        var unlisted = () => Client().GetPageIdsAsync("https://other.atlassian.net/wiki", Credentials, Scope, new ConfluenceRestrictionCache(), CancellationToken.None);

        await plain.Should().ThrowExactlyAsync<KnowledgeSourceRefusedException>().WithMessage(KnowledgeSourceHostPolicy.NotAbsoluteHttpsMessage);
        await unlisted.Should().ThrowExactlyAsync<KnowledgeSourceRefusedException>().WithMessage(KnowledgeSourceHostPolicy.NotListedMessage);
        _handler.Requests.Should().BeEmpty();
    }

    [TestCase("", Token)]
    [TestCase(Email, "  ")]
    [TestCase("a:b@example.test", Token)]
    public async Task MissingOrUnusableCredentials_AreRefusedBeforeAnyRequest(string email, string token)
    {
        var act = () => Client().GetChangedPagesAsync(Site, new ConfluenceCredentials(email, token), Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        await act.Should().ThrowExactlyAsync<KnowledgeSourceRefusedException>().WithMessage(ConfluenceClient.CredentialsMessage);
        _handler.Requests.Should().BeEmpty();
    }

    [Test]
    public void Credentials_PrintNeitherTheEmailNorTheToken()
    {
        Credentials.ToString().Should().NotContain(Email).And.NotContain(Token);
    }

    [Test]
    public async Task APage_IsReadWithEveryField()
    {
        _handler.Respond = x => x.Uri.AbsolutePath.Contains("/restriction/")
            ? Ok(Restriction())
            : Ok(Search([
                Page(
                    "300",
                    title: "Deploys",
                    version: 7,
                    when: "2026-11-30T09:15:00.000Z",
                    body: "<p>Ship it</p>",
                    ancestors: [("100", "Handbook"), ("200", "Ops")],
                    labels: ["runbook", "prod"],
                    webui: "/spaces/ENG/pages/300/Deploys"),
            ]));

        var listing = await Client().GetChangedPagesAsync(Site, Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        var page = listing.Pages.Should().ContainSingle().Subject;
        page.Id.Should().Be("300");
        page.Title.Should().Be("Deploys");
        page.SpaceKey.Should().Be("ENG");
        page.Version.Should().Be(7);
        page.LastModifiedUtc.Should().Be(new DateTime(2026, 11, 30, 9, 15, 0, DateTimeKind.Utc));
        page.LastModifiedUtc.Kind.Should().Be(DateTimeKind.Utc);
        page.StorageBody.Should().Be("<p>Ship it</p>");
        page.AncestorTitles.Should().Equal("Handbook", "Ops");
        page.Labels.Should().Equal("runbook", "prod");
        page.WebUrl.Should().Be("https://acme.atlassian.net/wiki/spaces/ENG/pages/300/Deploys");
        page.IsRestricted.Should().BeFalse();
        page.ToString().Should().NotContain("Ship it").And.NotContain("Deploys");
        _handler.Requests.Select(x => x.Uri.AbsolutePath).Should().Contain([
            "/wiki/rest/api/content/100/restriction/byOperation/read",
            "/wiki/rest/api/content/200/restriction/byOperation/read",
        ]);
    }

    [Test]
    public async Task AWebLinkOffTheSite_IsReplacedByTheSitesPageLink()
    {
        _handler.Respond = _ => Ok(Search([Page("301", webui: "//evil.example/steal")]));

        var listing = await Client().GetChangedPagesAsync(Site, Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        listing.Pages.Single().WebUrl.Should().Be("https://acme.atlassian.net/wiki/pages/viewpage.action?pageId=301");
    }

    [TestCase(true, false)]
    [TestCase(false, true)]
    public async Task APageWithItsOwnReadRestriction_IsRestricted_AndCarriesNoBody(bool users, bool groups)
    {
        _handler.Respond = _ => Ok(Search([Page("300", body: "<p>secret</p>", userRestricted: users, groupRestricted: groups)]));

        var listing = await Client().GetChangedPagesAsync(Site, Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        var page = listing.Pages.Single();
        page.IsRestricted.Should().BeTrue();
        page.StorageBody.Should().BeEmpty();
    }

    [Test]
    public async Task APageUnderARestrictedAncestor_IsRestricted()
    {
        _handler.Respond = x => x.Uri.AbsolutePath.Contains("/content/200/")
            ? Ok(Restriction(groups: 1))
            : x.Uri.AbsolutePath.Contains("/restriction/")
                ? Ok(Restriction())
                : Ok(Search([Page("300", body: "<p>secret</p>", ancestors: [("100", "Handbook"), ("200", "Private")])]));

        var listing = await Client().GetChangedPagesAsync(Site, Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        var page = listing.Pages.Single();
        page.IsRestricted.Should().BeTrue();
        page.StorageBody.Should().BeEmpty();
    }

    [TestCase(HttpStatusCode.Forbidden, ConfluencePageAccess.Restricted)]
    [TestCase(HttpStatusCode.NotFound, ConfluencePageAccess.Unverified)]
    public async Task AnAncestorTheAccountCannotRead_IsRestrictedOn403_AndUnverifiedOn404(HttpStatusCode status, ConfluencePageAccess access)
    {
        _handler.Respond = x => x.Uri.AbsolutePath.Contains("/restriction/")
            ? new HttpResponseMessage(status)
            : Ok(Search([Page("300", body: "<p>secret</p>", ancestors: [("100", "Handbook")])]));

        var listing = await Client().GetChangedPagesAsync(Site, Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        var page = listing.Pages.Single();
        page.Access.Should().Be(access);
        page.StorageBody.Should().BeEmpty();
    }

    [Test]
    public async Task APageWhoseOwnRestrictionsTheAccountMayNotRead_IsRestricted()
    {
        _handler.Respond = x => x.Uri.AbsolutePath.Contains("/restriction/")
            ? new HttpResponseMessage(HttpStatusCode.Forbidden)
            : Ok(Search([Page("300", includeRestrictions: false)]));

        var listing = await Client().GetChangedPagesAsync(Site, Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        listing.Pages.Single().Access.Should().Be(ConfluencePageAccess.Restricted);
    }

    [TestCase("doesNotSay")]
    [TestCase("notJson")]
    [TestCase("noRestrictions")]
    public async Task AnAncestorRestrictionThatDoesNotSay_IsUnverified(string answer)
    {
        _handler.Respond = x => !x.Uri.AbsolutePath.Contains("/restriction/")
            ? Ok(Search([Page("300", ancestors: [("100", "Handbook")])]))
            : answer switch
            {
                "doesNotSay" => Ok(new { operation = "read", restrictions = new { user = new { _expandable = "x" }, group = new { _expandable = "y" } } }),
                "notJson" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>sign in</html>") },
                _ => Ok(new { operation = "read" }),
            };

        var listing = await Client().GetChangedPagesAsync(Site, Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        listing.Pages.Single().Access.Should().Be(ConfluencePageAccess.Unverified);
    }

    [Test]
    public async Task AnAncestorWithoutAUsableId_IsNeverLookedUp_AndThePageIsUnverified()
    {
        _handler.Respond = x => x.Uri.AbsolutePath.Contains("/restriction/")
            ? Ok(Restriction())
            : Ok(Search([Page("300", ancestors: [("100", "Handbook"), ("../200", "Odd")])]));

        var listing = await Client().GetChangedPagesAsync(Site, Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        listing.Pages.Single().Access.Should().Be(ConfluencePageAccess.Unverified);
        _handler.Requests
            .Where(x => x.Uri.AbsolutePath.Contains("/restriction/"))
            .Select(x => x.Uri.AbsolutePath)
            .Should()
            .Equal("/wiki/rest/api/content/100/restriction/byOperation/read");
    }

    [Test]
    public async Task ARestrictedAncestor_WinsOverAnUnverifiedOne()
    {
        _handler.Respond = x => x.Uri.AbsolutePath.Contains("/content/200/")
            ? Ok(Restriction(users: 1))
            : x.Uri.AbsolutePath.Contains("/restriction/")
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : Ok(Search([Page("300", ancestors: [("100", "Gone"), ("200", "Private")])]));

        var listing = await Client().GetChangedPagesAsync(Site, Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        listing.Pages.Single().Access.Should().Be(ConfluencePageAccess.Restricted);
    }

    [TestCase(HttpStatusCode.InternalServerError)]
    [TestCase(HttpStatusCode.Unauthorized)]
    public async Task ARestrictionLookupThatFails_FailsTheListing(HttpStatusCode status)
    {
        _handler.Respond = x => x.Uri.AbsolutePath.Contains("/restriction/")
            ? new HttpResponseMessage(status)
            : Ok(Search([Page("300", ancestors: [("100", "Handbook")])]));

        var act = () => Client().GetChangedPagesAsync(Site, Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        var failure = (await act.Should().ThrowExactlyAsync<ConfluenceRequestException>()).Which;
        failure.Kind.Should().Be(ConfluenceFailureKind.HttpStatus);
        failure.StatusCode.Should().Be((int)status);
    }

    [Test]
    public async Task APageWhoseOwnRestrictionsWereNotExpanded_IsLookedUp()
    {
        _handler.Respond = x => x.Uri.AbsolutePath.Contains("/restriction/")
            ? Ok(Restriction(users: 1))
            : Ok(Search([Page("300", includeRestrictions: false)]));

        var listing = await Client().GetChangedPagesAsync(Site, Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        listing.Pages.Single().IsRestricted.Should().BeTrue();
        _handler.Requests.Select(x => x.Uri.AbsolutePath).Should().Contain("/wiki/rest/api/content/300/restriction/byOperation/read");
    }

    [Test]
    public async Task AnAncestorSharedByPages_IsLookedUpOncePerListing()
    {
        _handler.Respond = x => x.Uri.AbsolutePath.Contains("/restriction/")
            ? Ok(Restriction())
            : Ok(Search([Page("300", ancestors: [("100", "Handbook")]), Page("301", ancestors: [("100", "Handbook")])]));

        var listing = await Client().GetChangedPagesAsync(Site, Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        listing.Pages.Should().HaveCount(2).And.OnlyContain(x => !x.IsRestricted);
        _handler.Requests.Count(x => x.Uri.AbsolutePath.Contains("/content/100/")).Should().Be(1);
    }

    [Test]
    public async Task ASameSiteNextLink_IsFollowed_UntilTheLastPage()
    {
        const string next = "/rest/api/content/search?cql=x&cursor=abc&limit=50&expand=body.storage";
        _handler.Respond = x => x.Uri.Query.Contains("cursor=abc")
            ? Ok(Search([Page("302")]))
            : Ok(Search([Page("300"), Page("301")], next));

        var listing = await Client().GetChangedPagesAsync(Site, Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        listing.IsComplete.Should().BeTrue();
        listing.Pages.Select(x => x.Id).Should().Equal("300", "301", "302");
        var second = _handler.Requests[1].Uri;
        second.Host.Should().Be(Host);
        second.AbsolutePath.Should().Be("/wiki/rest/api/content/search");
        HttpUtility.ParseQueryString(second.Query)["cursor"].Should().Be("abc");
    }

    [Test]
    public async Task ANextLinkThatDroppedTheExpansions_GetsThemBack()
    {
        _handler.Respond = x => x.Uri.Query.Contains("cursor=abc")
            ? Ok(Search([Page("301")]))
            : Ok(Search([Page("300")], "/wiki/rest/api/content/search?cursor=abc&limit=50"));

        await Client().GetChangedPagesAsync(Site, Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        HttpUtility.ParseQueryString(_handler.Requests[1].Uri.Query)["expand"].Should().Be(ConfluenceClient.ChangedPagesExpand);
    }

    [TestCase("https://evil.example/wiki/rest/api/content/search?cursor=abc")]
    [TestCase("//evil.example/wiki/rest/api/content/search?cursor=abc")]
    [TestCase("http://acme.atlassian.net/wiki/rest/api/content/search?cursor=abc")]
    [TestCase("https://acme.atlassian.net:8443/wiki/rest/api/content/search?cursor=abc")]
    [TestCase("https://user@acme.atlassian.net/wiki/rest/api/content/search?cursor=abc")]
    [TestCase("/wiki/rest/api/space?cursor=abc")]
    [TestCase("/../admin/rest/api/content/search?cursor=abc")]
    public async Task ANextLinkOffTheSiteOrEndpoint_IsNotFollowed_AndTheListingIsIncomplete(string next)
    {
        _handler.Respond = _ => Ok(Search([Page("300")], next));

        var listing = await Client().GetChangedPagesAsync(Site, Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        listing.IsComplete.Should().BeFalse();
        listing.Stop.Should().Be(ConfluenceListingStop.NextLinkRefused);
        listing.Pages.Should().ContainSingle();
        _handler.Requests.Should().ContainSingle();
    }

    [Test]
    public async Task ARepeatedNextLink_StopsTheListing_AsIncomplete()
    {
        const string next = "/rest/api/content/search?cursor=same&expand=x";
        _handler.Respond = x => x.Uri.Query.Contains("cursor=same")
            ? Ok(Search([Page("301")], next))
            : Ok(Search([Page("300")], next));

        var listing = await Client().GetChangedPagesAsync(Site, Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        listing.IsComplete.Should().BeFalse();
        listing.Stop.Should().Be(ConfluenceListingStop.NextLinkRepeated);
        listing.Pages.Select(x => x.Id).Should().Equal("300", "301");
        _handler.Requests.Should().HaveCount(2);
    }

    [Test]
    public async Task ANextLinkWithNoResults_StopsTheListing_AsIncomplete()
    {
        _handler.Respond = _ => Ok(Search([], "/rest/api/content/search?cursor=again&expand=x"));

        var listing = await Client().GetChangedPagesAsync(Site, Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        listing.IsComplete.Should().BeFalse();
        listing.Stop.Should().Be(ConfluenceListingStop.EmptyPageWithNextLink);
        _handler.Requests.Should().ContainSingle();
    }

    [Test]
    public async Task ThePageBudget_StopsTheListing_AsIncomplete()
    {
        _handler.Respond = _ => Ok(Search([Page("300"), Page("301"), Page("302")]));

        var listing = await Client(maxPages: 2).GetChangedPagesAsync(Site, Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        listing.IsComplete.Should().BeFalse();
        listing.Stop.Should().Be(ConfluenceListingStop.BudgetReached);
        listing.Pages.Select(x => x.Id).Should().Equal("300", "301");
    }

    [Test]
    public async Task ThePageBudget_ReachedWithANextLink_DoesNotFollowIt()
    {
        _handler.Respond = _ => Ok(Search([Page("300"), Page("301")], "/rest/api/content/search?cursor=more&expand=x"));

        var listing = await Client(maxPages: 2).GetChangedPagesAsync(Site, Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        listing.IsComplete.Should().BeFalse();
        listing.Stop.Should().Be(ConfluenceListingStop.BudgetReached);
        _handler.Requests.Should().ContainSingle();
    }

    [Test]
    public async Task ThePageBudget_ReachedExactlyOnTheLastPage_IsComplete()
    {
        _handler.Respond = _ => Ok(Search([Page("300"), Page("301")]));

        var listing = await Client(maxPages: 2).GetChangedPagesAsync(Site, Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        listing.IsComplete.Should().BeTrue();
        listing.Pages.Should().HaveCount(2);
    }

    [Test]
    public async Task APageListedTwice_IsKeptOnce_InItsLaterPlace()
    {
        _handler.Respond = _ => Ok(Search([Page("300", version: 1), Page("301"), Page("300", version: 2)]));

        var listing = await Client().GetChangedPagesAsync(Site, Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        listing.Pages.Select(x => (x.Id, x.Version)).Should().Equal(("301", 3), ("300", 2));
    }

    [Test]
    public async Task A429WithRetryAfterSeconds_IsTriedAgainAfterThatWait_PlusJitter()
    {
        var calls = 0;
        _handler.Respond = _ => Interlocked.Increment(ref calls) == 1
            ? Status(HttpStatusCode.TooManyRequests, x => x.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(7)))
            : Ok(Search([Page("300")]));

        var listing = await Client().GetChangedPagesAsync(Site, Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        listing.Pages.Should().ContainSingle();
        _handler.Requests.Should().HaveCount(2);
        var wait = _time.Delays.Should().ContainSingle().Subject;
        wait.Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(7)).And.BeLessThan(TimeSpan.FromSeconds(8));
    }

    [Test]
    public async Task A503WithRetryAfterDate_WaitsUntilThatDate_OnTheInjectedClock()
    {
        var calls = 0;
        _handler.Respond = _ => Interlocked.Increment(ref calls) == 1
            ? Status(HttpStatusCode.ServiceUnavailable, x => x.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(Now.AddSeconds(5)))
            : Ok(Search([]));

        await Client().GetChangedPagesAsync(Site, Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        _time.Delays.Should().ContainSingle().Which.Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(5)).And.BeLessThan(TimeSpan.FromSeconds(6));
    }

    [Test]
    public async Task ARetryAfterLongerThanTheCap_FailsAtOnce_WithoutWaiting()
    {
        _handler.Respond = _ => Status(
            HttpStatusCode.TooManyRequests,
            x => x.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromHours(1)));

        var act = () => Client().GetChangedPagesAsync(Site, Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        var failure = (await act.Should().ThrowExactlyAsync<ConfluenceRequestException>()).Which;
        failure.StatusCode.Should().Be(429);
        _handler.Requests.Should().ContainSingle();
        _time.Delays.Should().BeEmpty();
    }

    [Test]
    public async Task ARateLimitThatDoesNotLift_FailsAfterTheLastAttempt_BackingOffBetween()
    {
        _handler.Respond = _ => Status(HttpStatusCode.TooManyRequests);

        var act = () => Client().GetChangedPagesAsync(Site, Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        var failure = (await act.Should().ThrowExactlyAsync<ConfluenceRequestException>()).Which;
        failure.Kind.Should().Be(ConfluenceFailureKind.HttpStatus);
        failure.StatusCode.Should().Be(429);
        _handler.Requests.Should().HaveCount(ConfluenceClient.MaxAttempts);
        _time.Delays.Should().HaveCount(ConfluenceClient.MaxAttempts - 1);
        _time.Delays[0].Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(1)).And.BeLessThan(TimeSpan.FromSeconds(2));
        _time.Delays[2].Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(4)).And.BeLessThan(TimeSpan.FromSeconds(5));
    }

    [Test]
    public async Task AnErrorStatus_FailsWithTheCodeOnly_NeverTheUrlCredentialsOrBody()
    {
        _handler.Respond = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError)
        {
            Content = new StringContent($"secret page text at {Site}/spaces/ENG for {Email}"),
        };

        var act = () => Client().GetChangedPagesAsync(Site, Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        var failure = (await act.Should().ThrowExactlyAsync<ConfluenceRequestException>()).Which;
        failure.Kind.Should().Be(ConfluenceFailureKind.HttpStatus);
        failure.StatusCode.Should().Be(500);
        failure.Message.Should().Contain("500");
        AssertNamesNothing(failure);
        _handler.Requests.Should().ContainSingle("a server error is not tried again");
    }

    [Test]
    public async Task AnUnreachableSite_FailsInFixedWording()
    {
        _handler.Respond = _ => throw new HttpRequestException(
            HttpRequestError.NameResolutionError, $"No such host is known ({Host}:443)");

        var act = () => Client().GetChangedPagesAsync(Site, Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        var failure = (await act.Should().ThrowExactlyAsync<ConfluenceRequestException>()).Which;
        failure.Kind.Should().Be(ConfluenceFailureKind.Unreachable);
        AssertNamesNothing(failure);
    }

    [Test]
    public async Task ATimeout_FailsAsTimedOut()
    {
        _handler.Respond = _ => throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout.");

        var act = () => Client().GetChangedPagesAsync(Site, Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        (await act.Should().ThrowExactlyAsync<ConfluenceRequestException>()).Which.Kind.Should().Be(ConfluenceFailureKind.TimedOut);
    }

    [TestCase("<html>sign in</html>")]
    [TestCase("{\"results\":\"none\"}")]
    [TestCase("{\"size\":0}")]
    [TestCase("[]")]
    [TestCase("{\"results\":[{\"id\":\"300\",\"title\":\"No body\",\"version\":{\"number\":1,\"when\":\"2026-11-30T09:15:00Z\"},\"ancestors\":[]}]}")]
    [TestCase("{\"results\":[{\"id\":\"../300\",\"title\":\"Bad id\"}]}")]
    [TestCase("{\"results\":[],\"_links\":{\"next\":42}}")]
    public async Task AMalformedAnswer_IsAFailure_NeverAnEmptySuccess(string body)
    {
        _handler.Respond = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

        var act = () => Client().GetChangedPagesAsync(Site, Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        (await act.Should().ThrowExactlyAsync<ConfluenceRequestException>()).Which.Kind.Should().Be(ConfluenceFailureKind.Malformed);
    }

    [Test]
    public async Task PageIds_SendTheScopeCqlWithoutAWindow_AndCarryEachPagesRestriction()
    {
        _handler.Respond = x => x.Uri.AbsolutePath.Contains("/restriction/")
            ? Ok(Restriction(users: 1))
            : Ok(Search([Page("300"), Page("301", groupRestricted: true), Page("302", ancestors: [("100", "Private")])]));

        var listing = await Client().GetPageIdsAsync(Site, Credentials, Scope, new ConfluenceRestrictionCache(), CancellationToken.None);

        listing.IsComplete.Should().BeTrue();
        listing.Pages.Should().Equal(
            new ConfluencePageRef("300", ConfluencePageAccess.Readable),
            new ConfluencePageRef("301", ConfluencePageAccess.Restricted),
            new ConfluencePageRef("302", ConfluencePageAccess.Restricted));
        var query = HttpUtility.ParseQueryString(_handler.Requests[0].Uri.Query);
        _handler.Requests[0].Uri.AbsolutePath.Should().Be("/wiki/rest/api/content/search");
        query["cql"].Should().Be("type = page AND space in (\"ENG\",\"OPS\") ORDER BY created ASC");
        query["expand"].Should().Be(ConfluenceClient.PageIdsExpand);
        query["limit"].Should().Be("100");
    }

    [Test]
    public async Task PageIds_WithARepeatedCursor_AreIncomplete()
    {
        const string next = "/rest/api/content/search?cursor=loop&expand=ancestors";
        _handler.Respond = _ => Ok(Search([Page("300")], next));

        var listing = await Client().GetPageIdsAsync(Site, Credentials, Scope, new ConfluenceRestrictionCache(), CancellationToken.None);

        listing.IsComplete.Should().BeFalse();
        listing.Stop.Should().Be(ConfluenceListingStop.NextLinkRepeated);
        _handler.Requests.Should().HaveCount(2);
    }

    [Test]
    public async Task PageIds_PastTheirBudget_AreIncomplete_AndTheNextLinkIsNotFollowed()
    {
        _handler.Respond = _ => Ok(Search([Page("300"), Page("301"), Page("302")], "/rest/api/content/search?cursor=more&expand=ancestors"));

        var listing = await Client(pageIdBudget: 2).GetPageIdsAsync(Site, Credentials, Scope, new ConfluenceRestrictionCache(), CancellationToken.None);

        listing.IsComplete.Should().BeFalse();
        listing.Stop.Should().Be(ConfluenceListingStop.BudgetReached);
        listing.Pages.Select(x => x.Id).Should().Equal("300", "301");
        _handler.Requests.Should().ContainSingle();
    }

    [Test]
    public async Task OneRestrictionCache_LooksAnAncestorUpOnce_AcrossTheListingsOfASync()
    {
        _handler.Respond = x => x.Uri.AbsolutePath.Contains("/restriction/")
            ? Ok(Restriction())
            : Ok(Search([Page("300", ancestors: [("100", "Handbook")])]));
        var cache = new ConfluenceRestrictionCache();
        var client = Client();

        await client.GetChangedPagesAsync(Site, Credentials, Scope, null, cache, CancellationToken.None);
        await client.GetPageIdsAsync(Site, Credentials, Scope, cache, CancellationToken.None);
        await client.GetPagesByIdAsync(Site, Credentials, Scope, ["300"], cache, CancellationToken.None);

        _handler.Requests.Count(x => x.Uri.AbsolutePath.Contains("/content/100/")).Should().Be(1);
        cache.Count.Should().Be(1);
    }

    [Test]
    public async Task AnAnswerOverTheSizeCap_IsReadAgainAtHalfThePageSize()
    {
        _handler.Respond = x => HttpUtility.ParseQueryString(x.Uri.Query)["limit"] == "50"
            ? TooLarge()
            : Ok(Search([Page("300"), Page("301")]));

        var listing = await Client().GetChangedPagesAsync(Site, Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        listing.IsComplete.Should().BeTrue();
        listing.OversizedPages.Should().Be(0);
        listing.Pages.Select(x => x.Id).Should().Equal("300", "301");
        _handler.Requests.Select(x => HttpUtility.ParseQueryString(x.Uri.Query)["limit"]).Should().Equal("50", "25");
        var retried = HttpUtility.ParseQueryString(_handler.Requests[1].Uri.Query);
        retried["cql"].Should().Be(HttpUtility.ParseQueryString(_handler.Requests[0].Uri.Query)["cql"]);
        retried["expand"].Should().Be(ConfluenceClient.ChangedPagesExpand);
    }

    [Test]
    public async Task ASinglePageStillOverTheSizeCap_IsSkippedAndCounted_AndTheListingGoesOnAtItsFullPageSize()
    {
        _handler.Respond = x =>
        {
            var query = HttpUtility.ParseQueryString(x.Uri.Query);
            if (query["cursor"] == "b")
            {
                return Ok(Search([Page("301")]));
            }

            return query["expand"] == ConfluenceClient.OversizedPageExpand
                ? Ok(Search([new { id = "300", version = new { number = 3 } }], "/rest/api/content/search?cursor=b&limit=1&expand=version"))
                : TooLarge();
        };

        var listing = await Client().GetChangedPagesAsync(Site, Credentials, Scope, null, new ConfluenceRestrictionCache(), CancellationToken.None);

        listing.IsComplete.Should().BeTrue();
        listing.OversizedPages.Should().Be(1);
        listing.Pages.Select(x => x.Id).Should().Equal("301");
        var queries = _handler.Requests
            .Select(x => HttpUtility.ParseQueryString(x.Uri.Query))
            .ToList();
        queries.Select(x => x["limit"]).Should().Equal("50", "25", "12", "6", "3", "1", "1", "50");
        queries[6]["expand"].Should().Be(ConfluenceClient.OversizedPageExpand);
        queries[7]["expand"].Should().Be(ConfluenceClient.ChangedPagesExpand);
        queries[7]["cursor"].Should().Be("b");
    }

    [Test]
    public async Task PagesById_AreReadInBatches_WithTheScopeCqlAndTheFullExpansions()
    {
        var ids = Enumerable.Range(1000, 60)
            .Select(x => x.ToString(CultureInfo.InvariantCulture))
            .ToList();
        _handler.Respond = x =>
        {
            var cql = HttpUtility.ParseQueryString(x.Uri.Query)["cql"]!;
            var asked = cql[(cql.IndexOf("id in (", StringComparison.Ordinal) + 7)..^1].Split(',');

            return Ok(Search(asked.Select(y => Page(y)).ToArray()));
        };

        var listing = await Client().GetPagesByIdAsync(Site, Credentials, Scope, ids, new ConfluenceRestrictionCache(), CancellationToken.None);

        listing.IsComplete.Should().BeTrue();
        listing.Pages.Select(x => x.Id).Should().Equal(ids);
        _handler.Requests.Should().HaveCount(2);
        var first = HttpUtility.ParseQueryString(_handler.Requests[0].Uri.Query);
        first["cql"].Should().Be($"type = page AND space in (\"ENG\",\"OPS\") AND id in ({string.Join(",", ids.Take(50))})");
        first["expand"].Should().Be(ConfluenceClient.ChangedPagesExpand);
        first["limit"].Should().Be("50");
        HttpUtility.ParseQueryString(_handler.Requests[1].Uri.Query)["cql"].Should().EndWith($"AND id in ({string.Join(",", ids.Skip(50))})");
    }

    [Test]
    public async Task PagesById_StopAtTheFirstBatchThatStopsEarly()
    {
        var ids = Enumerable.Range(1000, 60)
            .Select(x => x.ToString(CultureInfo.InvariantCulture))
            .ToList();
        _handler.Respond = _ => Ok(Search([Page("1000")], "https://evil.example/wiki/rest/api/content/search?cursor=abc"));

        var listing = await Client().GetPagesByIdAsync(Site, Credentials, Scope, ids, new ConfluenceRestrictionCache(), CancellationToken.None);

        listing.IsComplete.Should().BeFalse();
        listing.Stop.Should().Be(ConfluenceListingStop.NextLinkRefused);
        listing.Pages.Select(x => x.Id).Should().Equal("1000");
        _handler.Requests.Should().ContainSingle();
    }

    [TestCase("12a")]
    [TestCase("")]
    [TestCase("1) OR (type = blogpost")]
    public async Task PagesById_WithAnIdThatIsNotDigits_AreRefusedBeforeAnyRequest(string id)
    {
        var act = () => Client().GetPagesByIdAsync(Site, Credentials, Scope, ["300", id], new ConfluenceRestrictionCache(), CancellationToken.None);

        await act.Should().ThrowExactlyAsync<ArgumentException>();
        _handler.Requests.Should().BeEmpty();
    }

    [Test]
    public void Paging_IsReplaced_KeepingTheQueryAndTheCursor()
    {
        var uri = new Uri($"{Site}/rest/api/content/search?cql=type%20%3D%20page&cursor=abc&limit=50&expand=body.storage");

        var paged = ConfluenceClient.WithPaging(uri, 12, ConfluenceClient.OversizedPageExpand);

        paged.Host.Should().Be(Host);
        paged.AbsolutePath.Should().Be("/wiki/rest/api/content/search");
        var query = HttpUtility.ParseQueryString(paged.Query);
        query["cql"].Should().Be("type = page");
        query["cursor"].Should().Be("abc");
        query.GetValues("limit").Should().Equal("12");
        query.GetValues("expand").Should().Equal(ConfluenceClient.OversizedPageExpand);
    }

    [Test]
    public async Task EveryRequestOfAMultiCallSync_GoesToTheSiteOverHttps_WithTheBasicHeader()
    {
        var limited = 0;
        _handler.Respond = x =>
        {
            var path = x.Uri.AbsolutePath;
            var query = HttpUtility.ParseQueryString(x.Uri.Query);
            if (path.Contains("/restriction/"))
            {
                return path.Contains("/content/100/") && Interlocked.Increment(ref limited) == 1
                    ? Status(HttpStatusCode.TooManyRequests, y => y.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(1)))
                    : Ok(Restriction());
            }

            if (query["cursor"] == "two")
            {
                return Ok(Search([Page("302", includeRestrictions: false)]));
            }

            return query["cql"]!.Contains("id in", StringComparison.Ordinal)
                ? Ok(Search([Page("303")]))
                : Ok(Search([Page("300", ancestors: [("100", "Handbook")]), Page("301")], "/rest/api/content/search?cursor=two&expand=x"));
        };
        var cache = new ConfluenceRestrictionCache();
        var client = Client();

        await client.GetChangedPagesAsync(Site, Credentials, Scope, null, cache, CancellationToken.None);
        await client.GetPageIdsAsync(Site, Credentials, Scope, cache, CancellationToken.None);
        await client.GetPagesByIdAsync(Site, Credentials, Scope, ["303"], cache, CancellationToken.None);

        var basic = $"Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Email}:{Token}"))}";
        var paths = _handler.Requests
            .Select(x => x.Uri.AbsolutePath)
            .ToList();
        paths.Should().Equal(
            "/wiki/rest/api/content/search",
            "/wiki/rest/api/content/100/restriction/byOperation/read",
            "/wiki/rest/api/content/100/restriction/byOperation/read",
            "/wiki/rest/api/content/search",
            "/wiki/rest/api/content/302/restriction/byOperation/read",
            "/wiki/rest/api/content/search",
            "/wiki/rest/api/content/search",
            "/wiki/rest/api/content/search");
        _handler.Requests.Should().OnlyContain(x => x.Uri.Scheme == "https"
            && x.Uri.Host == Host
            && x.Uri.IsDefaultPort
            && x.Authorization == basic);
    }

    [Test]
    public async Task ConnectionTest_WithEverySpaceFound_IsOk()
    {
        _handler.Respond = _ => Ok(new { results = new[] { new { key = "ENG" }, new { key = "ops" } } });

        var result = await Client().TestConnectionAsync(Site, Credentials, ["ENG", "OPS"], CancellationToken.None);

        result.Should().Be(new ConfluenceConnectionTestResult(ConfluenceConnectionStatus.Ok, 200));
        var request = _handler.Requests.Should().ContainSingle().Subject;
        request.Uri.AbsolutePath.Should().Be("/wiki/rest/api/space");
        HttpUtility.ParseQueryString(request.Uri.Query).GetValues("spaceKey").Should().Equal("ENG", "OPS");
        request.Authorization.Should().StartWith("Basic ");
    }

    [Test]
    public async Task ConnectionTest_WithASpaceMissing_IsNotFound()
    {
        _handler.Respond = _ => Ok(new { results = new[] { new { key = "ENG" } } });

        var result = await Client().TestConnectionAsync(Site, Credentials, ["ENG", "OPS"], CancellationToken.None);

        result.Status.Should().Be(ConfluenceConnectionStatus.NotFound);
    }

    [TestCase(HttpStatusCode.Unauthorized, ConfluenceConnectionStatus.Unauthorized)]
    [TestCase(HttpStatusCode.Forbidden, ConfluenceConnectionStatus.Forbidden)]
    [TestCase(HttpStatusCode.NotFound, ConfluenceConnectionStatus.NotFound)]
    [TestCase(HttpStatusCode.InternalServerError, ConfluenceConnectionStatus.UnexpectedResponse)]
    public async Task ConnectionTest_MapsTheStatus(HttpStatusCode status, ConfluenceConnectionStatus expected)
    {
        _handler.Respond = _ => new HttpResponseMessage(status);

        var result = await Client().TestConnectionAsync(Site, Credentials, ["ENG"], CancellationToken.None);

        result.Should().Be(new ConfluenceConnectionTestResult(expected, (int)status));
    }

    [TestCase("known", ConfluenceConnectionStatus.Ok)]
    [TestCase("anonymous", ConfluenceConnectionStatus.Unauthorized)]
    public async Task ConnectionTest_WithoutSpaces_ReadsTheCurrentUser(string type, ConfluenceConnectionStatus expected)
    {
        _handler.Respond = _ => Ok(new { type, accountId = "abc" });

        var result = await Client().TestConnectionAsync(Site, Credentials, [], CancellationToken.None);

        result.Status.Should().Be(expected);
        _handler.Requests.Should().ContainSingle().Which.Uri.AbsolutePath.Should().Be("/wiki/rest/api/user/current");
    }

    [Test]
    public async Task ConnectionTest_OnAnUnreachableSite_IsUnreachable()
    {
        _handler.Respond = _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused");

        var result = await Client().TestConnectionAsync(Site, Credentials, ["ENG"], CancellationToken.None);

        result.Should().Be(new ConfluenceConnectionTestResult(ConfluenceConnectionStatus.Unreachable, null));
    }

    [Test]
    public async Task ConnectionTest_OnAnAnswerThatIsNotJson_IsAnUnexpectedResponse()
    {
        _handler.Respond = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>login</html>") };

        var result = await Client().TestConnectionAsync(Site, Credentials, ["ENG"], CancellationToken.None);

        result.Status.Should().Be(ConfluenceConnectionStatus.UnexpectedResponse);
    }

    [Test]
    public async Task ConnectionTest_WithAnInvalidSpaceKey_IsRefusedBeforeAnyRequest()
    {
        var act = () => Client().TestConnectionAsync(Site, Credentials, ["ENG\"x"], CancellationToken.None);

        await act.Should().ThrowExactlyAsync<KnowledgeSourceRefusedException>().WithMessage(ConfluenceClient.SpaceKeyMessage);
        _handler.Requests.Should().BeEmpty();
    }

    private static void AssertNamesNothing(Exception failure)
    {
        foreach (var exception in new[] { failure, failure.InnerException }.OfType<Exception>())
        {
            exception.Message.Should()
                .NotContain(Host)
                .And.NotContain("/wiki")
                .And.NotContain(Token)
                .And.NotContain(Email)
                .And.NotContain("secret page text");
        }
    }

    private ConfluenceClient Client(int maxPages = KnowledgeSourceOptions.DefaultMaxPagesPerSync, int pageIdBudget = ConfluenceClient.MaxListedPageIds)
    {
        var options = Options.Create(new KnowledgeSourceOptions { Enabled = true, AllowedHosts = [Host], MaxPagesPerSync = maxPages });
        var factory = new Mock<IHttpClientFactory>();
        factory
            .Setup(x => x.CreateClient(BeaconHttpClients.Confluence))
            .Returns(() => new HttpClient(_handler, disposeHandler: false));

        return new ConfluenceClient(factory.Object, new KnowledgeSourceHostPolicy(options), options, _time) { PageIdBudget = pageIdBudget };
    }

    private static object Search(object[] pages, string? next = null)
    {
        return new
        {
            results = pages,
            start = 0,
            limit = 50,
            size = pages.Length,
            _links = new { @base = Site, context = "/wiki", next },
        };
    }

    private static object Page(
        string id,
        string title = "Page",
        int version = 3,
        string when = "2026-11-30T09:15:00.000Z",
        string body = "<p>Hello</p>",
        (string Id, string Title)[]? ancestors = null,
        string[]? labels = null,
        bool userRestricted = false,
        bool groupRestricted = false,
        bool includeRestrictions = true,
        string? webui = null)
    {
        var page = new Dictionary<string, object?>
        {
            ["id"] = id,
            ["type"] = "page",
            ["status"] = "current",
            ["title"] = title,
            ["space"] = new { key = "ENG", name = "Engineering" },
            ["version"] = new { number = version, when },
            ["ancestors"] = (ancestors ?? []).Select(x => new { id = x.Id, type = "page", title = x.Title }).ToArray(),
            ["body"] = new { storage = new { value = body, representation = "storage" } },
            ["metadata"] = new { labels = new { results = (labels ?? []).Select(x => new { prefix = "global", name = x }).ToArray() } },
            ["_links"] = new { webui = webui ?? $"/spaces/ENG/pages/{id}" },
        };

        if (includeRestrictions)
        {
            page["restrictions"] = new
            {
                read = new { operation = "read", restrictions = Restrictions(userRestricted ? 1 : 0, groupRestricted ? 1 : 0) },
            };
        }

        return page;
    }

    private static object Restriction(int users = 0, int groups = 0)
    {
        return new { operation = "read", restrictions = Restrictions(users, groups) };
    }

    private static object Restrictions(int users, int groups)
    {
        return new
        {
            user = new { results = Enumerable.Range(0, users).Select(x => new { accountId = $"u{x}" }).ToArray(), size = users },
            group = new { results = Enumerable.Range(0, groups).Select(x => new { name = $"g{x}" }).ToArray(), size = groups },
        };
    }

    private static HttpResponseMessage Ok(object body)
    {
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
    }

    private static HttpResponseMessage Status(HttpStatusCode status, Action<HttpResponseMessage>? configure = null)
    {
        var response = new HttpResponseMessage(status);
        configure?.Invoke(response);

        return response;
    }

    // An answer whose body cannot be read, as one over the client's size cap.
    private static HttpResponseMessage TooLarge()
    {
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new UnreadableStream()) };
    }

    private sealed record SentRequest(Uri Uri, string? Authorization, IReadOnlyList<string> Accept);

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly List<SentRequest> _requests = [];

        public Func<SentRequest, HttpResponseMessage> Respond { get; set; } = _ => new HttpResponseMessage(HttpStatusCode.OK);

        public IReadOnlyList<SentRequest> Requests
        {
            get
            {
                lock (_requests)
                {
                    return _requests.ToList();
                }
            }
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var sent = new SentRequest(
                request.RequestUri!,
                request.Headers.Authorization?.ToString(),
                request.Headers.Accept.Select(x => x.MediaType ?? string.Empty).ToList());
            lock (_requests)
            {
                _requests.Add(sent);
            }

            return Task.FromResult(Respond(sent));
        }
    }

    private sealed class UnreadableStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("The answer is over the size cap.");

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            throw new IOException("The answer is over the size cap.");

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw new IOException("The answer is over the size cap.");

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    // A clock that never sleeps: every timer fires at once, and the waits asked for are recorded.
    private sealed class RecordingTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private readonly List<TimeSpan> _delays = [];

        public IReadOnlyList<TimeSpan> Delays
        {
            get
            {
                lock (_delays)
                {
                    return _delays.ToList();
                }
            }
        }

        public override DateTimeOffset GetUtcNow() => now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            lock (_delays)
            {
                _delays.Add(dueTime);
            }

            ThreadPool.QueueUserWorkItem(_ => callback(state));

            return new FiredTimer();
        }

        private sealed class FiredTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
