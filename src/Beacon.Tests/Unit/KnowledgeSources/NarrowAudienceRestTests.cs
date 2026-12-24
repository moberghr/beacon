using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.RegularExpressions;
using Beacon.Api.Authentication;
using Beacon.Api.Endpoints;
using Beacon.Core.Authorization;
using Beacon.Core.Authorization.ProjectAccess;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.Handlers.KnowledgeSources;
using Beacon.Core.Handlers.Projects;
using Beacon.Core.HostDocs;
using Beacon.Core.Mcp;
using Beacon.Core.Models;
using Beacon.Core.SecurityAudit;
using Beacon.Core.Services;
using Beacon.Tests.Common;
using Beacon.Tests.Unit.HostDocs;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using NUnit.Framework;

namespace Beacon.Tests.Unit.KnowledgeSources;

/// <summary>
/// A caller whose highest document audience is narrower than the project (<c>SignedIn</c>, <c>Public</c>) reaches nothing
/// but imported documents through the REST API (§1.18): every route <c>MapBeaconApi</c> maps is refused with 403 before
/// anything of it runs, but the three that serve documents and the anonymous ones, and every MediatR request but the three
/// behind them is refused again in the pipeline.
/// </summary>
[TestFixture]
public class NarrowAudienceRestTests
{
    private const int ProjectId = 5;

    private static readonly string[] DocumentRoutes = ["GetImportedDocument", "GetImportedDocuments", "GetQuestionAnswers"];

    [Test]
    public async Task EveryRoute_IsRefused_ButTheDocumentReadsAndTheAnonymousOnes(
        [Values(DocumentAudience.SignedIn, DocumentAudience.Public)] DocumentAudience audience,
        [Values] bool apiKey)
    {
        var mediator = new Mock<IMediator>(MockBehavior.Strict);
        var audit = new RecordingSecurityAudit();
        await using var app = await StartAsync(mediator.Object, audit, apiKey ? Key(audience.ToString()) : AdminWith(audience.ToString()));
        var anonymous = AnonymousRoutes(app);
        var routes = BeaconApiRoutes.RoutesOf(app)
            .Where(x => !DocumentRoutes.Contains(x.Name))
            .Where(x => !anonymous.Contains(x.Key))
            .ToList();
        routes.Should().HaveCountGreaterThan(200);
        var refusedByAudience = 0;
        var unproven = new List<string>();

        foreach (var route in routes)
        {
            using var response = await SendAsync(app, route);
            var body = await response.Content.ReadAsStringAsync();
            if (body.Contains(DocumentAudienceRefusals.DocumentsOnlyMessage, StringComparison.Ordinal))
            {
                refusedByAudience++;
            }
            else
            {
                unproven.Add($"{route.Key} {(int)response.StatusCode}");
            }
        }

        mediator.Invocations.Should().BeEmpty("no request of any of these routes was sent");
        // Its body does not bind from {}, which is answered before any filter runs; it is mapped in the same group.
        unproven.Should().Equal("POST /beacon/api/ai-actors/ 400");
        audit.Events.Should().HaveCount(refusedByAudience);
        var refusal = audit.Events[0];
        refusal.Action.Should().Be(SecurityAuditActions.DocumentAudienceRefused);
        refusal.Outcome.Should().Be(SecurityAuditOutcomes.Refused);
        refusal.DetailsJson.Should().Contain("rest_api");
    }

    // The marker opens a route to such a caller, so its set is pinned.
    [Test]
    public async Task ExactlyTheThreeDocumentReads_AreMarkedAsServingDocuments_AndTheAnonymousRoutesAreKnown()
    {
        await using var app = BeaconApiRoutes.CreateBuilder().Build();
        app.MapBeaconApi();
        var endpoints = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(x => x.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(x => x.RoutePattern.RawText!.StartsWith("/beacon/api", StringComparison.Ordinal))
            .ToList();

        var marked = endpoints.Where(x => x.Metadata.GetMetadata<ServesImportedDocumentsMetadata>() != null).ToList();

        marked.Select(x => x.Metadata.GetMetadata<IEndpointNameMetadata>()!.EndpointName).Should().BeEquivalentTo(DocumentRoutes);
        marked.Should().OnlyContain(x => x.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.SequenceEqual(new[] { "GET" }));

        // A new anonymous route passes the audience filter: it may give a caller no more than a signed-out visitor.
        AnonymousRoutes(app).Should().BeEquivalentTo(
            "GET /beacon/api/health",
            "GET /beacon/api/auth/me",
            "GET /beacon/api/auth/sso",
            "GET /beacon/api/csrf",
            "POST /beacon/api/embed/tokens",
            "POST /beacon/api/embed/render");
    }

    [Test]
    public async Task TheDocumentReads_ReachTheirRequests([Values(DocumentAudience.SignedIn, DocumentAudience.Public)] DocumentAudience audience)
    {
        var mediator = new Mock<IMediator>();
        mediator
            .Setup(x => x.Send(It.IsAny<GetImportedDocumentsQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GetImportedDocumentsResult([]));
        mediator
            .Setup(x => x.Send(It.IsAny<GetImportedDocumentQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GetImportedDocumentResult(null));
        var audit = new RecordingSecurityAudit();
        await using var app = await StartAsync(mediator.Object, audit, Key(audience.ToString()));

        foreach (var route in BeaconApiRoutes.RoutesOf(app).Where(x => DocumentRoutes.Contains(x.Name)).ToList())
        {
            using var response = await SendAsync(app, route);
            response.StatusCode.Should().NotBe(HttpStatusCode.Forbidden, route.ToString());
        }

        mediator.Invocations.Select(x => x.Arguments[0].GetType()).Should().BeEquivalentTo(
            [typeof(GetImportedDocumentsQuery), typeof(GetImportedDocumentQuery), typeof(GetQuestionAnswersQuery)]);
        audit.Events.Should().BeEmpty();
    }

    // A key or caller without the claim, or with a value that is not a name, is treated as Public.
    [TestCase(null, true, DocumentAudience.Public)]
    [TestCase("", true, DocumentAudience.Public)]
    [TestCase("0", true, DocumentAudience.Public)]
    [TestCase("project", true, DocumentAudience.Public)]
    [TestCase("Everyone", true, DocumentAudience.Public)]
    [TestCase("Project", true, DocumentAudience.Project)]
    [TestCase("SignedIn", true, DocumentAudience.SignedIn)]
    [TestCase("Public", true, DocumentAudience.Public)]
    [TestCase(null, false, DocumentAudience.Project)]
    [TestCase("SignedIn", false, DocumentAudience.SignedIn)]
    [TestCase("0", false, DocumentAudience.Public)]
    public void TheHighestAudience_ComesFromTheCredential_AndFailsClosed(string? claim, bool apiKey, DocumentAudience expected)
    {
        var principal = apiKey ? Key(claim) : AdminWith(claim);

        DocumentAudienceResolver.HighestOf(principal).Audience.Should().Be(expected);
    }

    [Test]
    public void TheHighestAudience_OfAMappedCallerWithoutTheClaim_IsPublic_AndWithoutARequestTheProject()
    {
        var mapped = new ClaimsPrincipal(new ClaimsIdentity([new Claim(McpCallerClaimTypes.AuthMethod, McpCallerClaimTypes.McpCallerAuthMethod)], "Bearer"));

        DocumentAudienceResolver.HighestOf(mapped).Audience.Should().Be(DocumentAudience.Public);
        DocumentAudienceResolver.HighestOf(null).Audience.Should().Be(DocumentAudience.Project);
        DocumentAudienceResolver.HighestOf(new ClaimsPrincipal(new ClaimsIdentity())).Audience.Should().Be(DocumentAudience.Project);
    }

    [Test]
    public void SeveralClaims_GiveTheNarrowest()
    {
        var principal = Key("Project");
        principal.AddIdentity(new ClaimsIdentity([new Claim(McpCallerClaimTypes.MaxDocumentAudience, "SignedIn")]));

        DocumentAudienceResolver.HighestOf(principal).Audience.Should().Be(DocumentAudience.SignedIn);
    }

    // A higher enum value is a narrower audience: allowed is what the caller is served, whatever the numbers say.
    [Test]
    public void ARequestedAudience_IsServed_WhenItIsNoWiderThanTheHighest_AndRefusedOtherwise(
        [Values] DocumentAudience highest,
        [Values] DocumentAudience requested)
    {
        (DocumentAudience Highest, DocumentAudience Requested)[] allowed =
        [
            (DocumentAudience.Project, DocumentAudience.Project),
            (DocumentAudience.Project, DocumentAudience.SignedIn),
            (DocumentAudience.Project, DocumentAudience.Public),
            (DocumentAudience.SignedIn, DocumentAudience.SignedIn),
            (DocumentAudience.SignedIn, DocumentAudience.Public),
            (DocumentAudience.Public, DocumentAudience.Public)
        ];
        var resolver = TestAudiences.Of(highest);

        var act = () => resolver.Resolve(requested);

        resolver.Resolve(null).Audience.Should().Be(highest);
        if (allowed.Contains((highest, requested)))
        {
            act().Audience.Should().Be(requested);
        }
        else
        {
            act.Should().Throw<BeaconForbiddenException>("a wider audience is refused, not lowered");
        }
    }

    [Test]
    public void AnUndefinedRequestedAudience_IsRefused()
    {
        var act = () => TestAudiences.Project.Resolve((DocumentAudience)9);

        act.Should().Throw<BeaconForbiddenException>();
    }

    // The pipeline refuses it too, so a host endpoint or a new route that forgets the audience still serves nothing.
    [Test]
    public async Task AnyOtherMediatRRequest_IsRefusedInThePipeline([Values(DocumentAudience.SignedIn, DocumentAudience.Public)] DocumentAudience audience)
    {
        BeaconApiRoutes.RequestTypes().Where(x => typeof(IServesImportedDocuments).IsAssignableFrom(x)).Should().BeEquivalentTo(
            [typeof(GetImportedDocumentsQuery), typeof(GetImportedDocumentQuery), typeof(GetQuestionAnswersQuery)]);
        var audit = new RecordingSecurityAudit();
        await using var provider = Pipeline(audience, audit);
        var behaviour = new ProjectAuthorizationBehavior<GetProjectDetailQuery, GetProjectDetailResult>(provider);
        var reached = false;

        var act = () => behaviour.Handle(
            new GetProjectDetailQuery(ProjectId),
            _ =>
            {
                reached = true;

                return Task.FromResult(new GetProjectDetailResult(null));
            },
            CancellationToken.None);

        (await act.Should().ThrowAsync<BeaconForbiddenException>()).Which.Message.Should().Be(DocumentAudienceRefusals.DocumentsOnlyMessage);
        reached.Should().BeFalse();
        var refusal = audit.Single();
        refusal.Action.Should().Be(SecurityAuditActions.DocumentAudienceRefused);
        refusal.Outcome.Should().Be(SecurityAuditOutcomes.Refused);
    }

    // The document reads, for a host document of each audience.
    [TestCase(DocumentAudience.Project, new[] { 10, 11, 12 })]
    [TestCase(DocumentAudience.SignedIn, new[] { 11, 12 })]
    [TestCase(DocumentAudience.Public, new[] { 12 })]
    public async Task TheDocumentReads_ReturnTheCallersAudiencesOnly(DocumentAudience highest, int[] served)
    {
        var store = new DocsStore();
        foreach (var audience in Enum.GetValues<DocumentAudience>())
        {
            store.Documents.Add(new ProjectImportedDocument
            {
                Id = 10 + (int)audience,
                ProjectId = ProjectId,
                SourceKey = "docs:x",
                Path = $"doc-{audience}",
                Title = audience.ToString(),
                Content = "text",
                ContentHash = "hash",
                HostAudience = audience
            });
        }

        var factory = store.Factory().Object;
        var audiences = TestAudiences.Of(highest);

        var list = await new GetImportedDocumentsHandler(factory, audiences).Handle(new GetImportedDocumentsQuery(ProjectId), CancellationToken.None);

        list.Documents.Select(x => x.Id).Should().BeEquivalentTo(served);
        foreach (var id in new[] { 10, 11, 12 })
        {
            var read = () => new GetImportedDocumentHandler(factory, audiences).Handle(new GetImportedDocumentQuery(ProjectId, id), CancellationToken.None);
            if (served.Contains(id))
            {
                (await read()).Document!.Id.Should().Be(id);
            }
            else
            {
                await read.Should().ThrowAsync<BeaconNotFoundException>("the answer of a document that does not exist");
            }
        }
    }

    // The pairs of one source share its audience, so each audience of the source is read by each caller.
    [Test]
    public async Task TheQuestionAnswerList_ReturnsTheCallersAudiencesOnly([Values] DocumentAudience highest, [Values] DocumentAudience source)
    {
        var store = new DocsStore();
        store.Documents.Add(new ProjectImportedDocument
        {
            Id = 20,
            ProjectId = ProjectId,
            SourceKey = "qa:3",
            Path = "pair",
            Title = "How do refunds work?",
            Content = "How do refunds work?\n\nWithin 30 days.",
            ContentHash = "hash",
            KnowledgeSourceId = 3,
            KnowledgeSource = new ProjectKnowledgeSource { Id = 3, ProjectId = ProjectId, Name = "faq", Type = KnowledgeSourceType.QuestionAnswers, Audience = source }
        });
        var audiences = TestAudiences.Of(highest);

        var page = await new GetQuestionAnswersHandler(store.Factory().Object, audiences).Handle(new GetQuestionAnswersQuery { ProjectId = ProjectId }, CancellationToken.None);

        page.Items.Should().HaveCount(audiences.Highest.Served.Contains(source) ? 1 : 0);
    }

    // A host's own request principal that leaves the audience out would make the handlers serve the project.
    [Test]
    public async Task AHostPrincipalWiderThanTheCredential_IsRefusedTheDocumentReadsToo()
    {
        var mediator = new Mock<IMediator>(MockBehavior.Strict);
        var audit = new RecordingSecurityAudit();
        await using var app = await StartAsync(mediator.Object, audit, Key("Public"), TestAudiences.Project);

        foreach (var route in BeaconApiRoutes.RoutesOf(app).Where(x => DocumentRoutes.Contains(x.Name)).ToList())
        {
            using var response = await SendAsync(app, route);
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden, route.ToString());
        }

        mediator.Invocations.Should().BeEmpty();
    }

    // A marked request passes the audience and is then checked like any other: the project's access still decides.
    [Test]
    public async Task AMarkedRequest_ReachesItsHandler_WhenTheCallerMayReadTheProject([Values(DocumentAudience.SignedIn, DocumentAudience.Public)] DocumentAudience audience)
    {
        var audit = new RecordingSecurityAudit();
        await using var provider = Pipeline(audience, audit);
        var behaviour = new ProjectAuthorizationBehavior<UncheckedDocumentRead, string>(provider);

        var answer = await behaviour.Handle(new UncheckedDocumentRead(), _ => Task.FromResult("documents"), CancellationToken.None);

        answer.Should().Be("documents");
        audit.Events.Should().BeEmpty();
    }

    [Test]
    public async Task TheAnonymousRoutes_AnswerANarrowCaller_AsTheyAnswerAnyone()
    {
        var audit = new RecordingSecurityAudit();
        await using var app = await StartAsync(Mock.Of<IMediator>(), audit, Key("Public"));

        using var health = await app.GetTestClient().GetAsync("/beacon/api/health");
        using var sso = await app.GetTestClient().GetAsync("/beacon/api/auth/sso");

        health.StatusCode.Should().NotBe(HttpStatusCode.Forbidden);
        sso.StatusCode.Should().NotBe(HttpStatusCode.Forbidden);
        audit.Events.Should().BeEmpty();
    }

    private sealed record UncheckedDocumentRead : IServesImportedDocuments;

    private static ServiceProvider Pipeline(DocumentAudience audience, RecordingSecurityAudit audit)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(TestAudiences.Of(audience));
        services.AddSingleton<ISecurityAuditRecorder>(audit);
        services.AddSingleton(TestProjectAccess.Actors());
        services.AddScoped<DocumentAudienceRefusals>();

        return services.BuildServiceProvider();
    }

    private static HashSet<string> AnonymousRoutes(WebApplication app)
    {
        return ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(x => x.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(x => x.RoutePattern.RawText!.StartsWith("/beacon/api", StringComparison.Ordinal))
            .Where(x => x.Metadata.GetMetadata<IAllowAnonymous>() != null)
            .SelectMany(x => x.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Select(y => $"{y} {x.RoutePattern.RawText}"))
            .ToHashSet(StringComparer.Ordinal);
    }

    private static async Task<HttpResponseMessage> SendAsync(WebApplication app, BeaconApiRoute route)
    {
        var path = Regex.Replace(route.Pattern, @"\{[^}]+\}", "5", RegexOptions.None, TimeSpan.FromSeconds(1)) + "?asHtml=false";
        using var message = new HttpRequestMessage(new HttpMethod(route.Method), path);
        if (route.Method is "POST" or "PUT" or "PATCH")
        {
            message.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        }

        return await app.GetTestClient().SendAsync(message);
    }

    private static async Task<WebApplication> StartAsync(IMediator mediator, RecordingSecurityAudit audit, ClaimsPrincipal caller, IDocumentAudienceResolver? audiences = null)
    {
        var builder = BeaconApiRoutes.CreateBuilder();
        builder.Services.AddSingleton(mediator);
        builder.Services.AddWebRequestPrincipal();
        builder.Services.AddSingleton<IDocumentAudienceResolver, DocumentAudienceResolver>();
        if (audiences != null)
        {
            builder.Services.AddSingleton(audiences);
        }

        var admin = new BeaconActor("ext-ada", true) { Kind = BeaconPrincipalKind.User, BeaconUserId = 7, IsActiveUser = true };
        builder.Services.AddSingleton(Mock.Of<IBeaconActorAccessor>(x => x.GetCurrentAsync(It.IsAny<CancellationToken>()) == Task.FromResult(admin)));
        builder.Services.AddScoped<DocumentAudienceRefusals>();
        builder.Services.AddSingleton<ISecurityAuditRecorder>(audit);
        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            context.User = caller;
            await next(context);
        });
        app.UseRouting();
        app.UseAuthorization();
        app.MapBeaconApi();
        await app.StartAsync();

        return app;
    }

    private static ClaimsPrincipal Key(string? audience)
    {
        return Principal(
            audience,
            "ApiKey",
            new Claim(McpCallerClaimTypes.AuthMethod, McpCallerClaimTypes.ApiKeyAuthMethod),
            new Claim(McpCallerClaimTypes.ApiKeyId, "3"),
            new Claim(McpCallerClaimTypes.Scope, "Execute"),
            new Claim(McpCallerClaimTypes.AllowedProjects, "[5]"));
    }

    // A principal every route policy admits, so only the audience can refuse it.
    private static ClaimsPrincipal AdminWith(string? audience)
    {
        return Principal(audience, "Test", new Claim(ClaimTypes.Role, RoleService.RoleNames.Admin));
    }

    private static ClaimsPrincipal Principal(string? audience, string scheme, params Claim[] claims)
    {
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "7"), .. claims], scheme);
        if (audience != null)
        {
            identity.AddClaim(new Claim(McpCallerClaimTypes.MaxDocumentAudience, audience));
        }

        return new ClaimsPrincipal(identity);
    }
}
