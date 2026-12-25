using System.Security.Claims;
using Beacon.AI.Services.Documentation;
using Beacon.AI.Services.Knowledge;
using Beacon.Core.Configuration;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.HostDocs;
using Beacon.Core.HostEndpoints;
using Beacon.Core.Mcp;
using Beacon.Core.SecurityAudit;
using Beacon.MCP;
using Beacon.MCP.HostEndpoints;
using Beacon.MCP.Services;
using Beacon.MCP.Tools;
using Beacon.Tests.Common;
using Beacon.Tests.Unit.HostDocs;
using Beacon.Tests.Unit.HostEndpoints;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Moq;
using NUnit.Framework;

namespace Beacon.Tests.Unit.KnowledgeSources;

/// <summary>
/// A caller whose highest document audience is narrower than the project (<c>SignedIn</c>, <c>Public</c>) reaches nothing
/// but imported documents over MCP (§1.18): it sees and calls three tools, whatever other tool sources the host has, those
/// three return its documents only, and a wider audience is refused and audited.
/// </summary>
[TestFixture]
public class NarrowAudienceMcpTests
{
    private const int ProjectId = 5;

    private static readonly string[] DocumentTools = ["get_context", "get_documentation", "search"];

    private DocsStore _store = null!;
    private DocsStore _audit = null!;

    [SetUp]
    public void SetUp()
    {
        _audit = new DocsStore();
        _store = new DocsStore();
        _store.Projects.Add(new Project { Id = ProjectId, Name = "Finance", Description = "internal description" });
        foreach (var audience in Enum.GetValues<DocumentAudience>())
        {
            _store.Documents.Add(new ProjectImportedDocument
            {
                Id = 10 + (int)audience,
                ProjectId = ProjectId,
                SourceKey = "docs:x",
                Path = $"{audience}.md",
                Title = $"For {audience}",
                Content = $"text for {audience}",
                ContentHash = "hash",
                HostAudience = audience
            });
        }
    }

    [Test]
    public async Task TheToolList_HoldsTheThreeDocumentTools_WhateverTheHostServes([Values(DocumentAudience.SignedIn, DocumentAudience.Public)] DocumentAudience audience)
    {
        await using var narrow = await StartHostAsync(audience);
        await using var client = await ConnectAsync(narrow);

        var tools = await client.ListToolsAsync();

        tools.Select(x => x.Name).Should().BeEquivalentTo(DocumentTools, "the host also has endpoint tools");
    }

    // Every built-in tool, a host endpoint tool, the saved-query tools and their search forms, and a name nothing serves.
    [Test]
    public async Task EveryOtherTool_IsRefused_BeforeItRuns_AndAudited(
        [Values(DocumentAudience.SignedIn, DocumentAudience.Public)] DocumentAudience audience,
        [Values] bool underAWiderResolver)
    {
        await using var host = await StartHostAsync(audience, x =>
        {
            if (underAWiderResolver)
            {
                x.AddSingleton(TestAudiences.Project);
            }
        });
        await using var client = await ConnectAsync(host);
        string[] refused =
        [
            .. BeaconMcpOptions.AllBuiltInTools.Except(DocumentTools),
            "api_thing_by_id",
            "search_api",
            "call_api",
            "q_monthly_revenue",
            "search_saved_queries",
            "run_saved_query",
            "SEARCH",
            "nothing_serves_this"
        ];
        BeaconMcpOptions.AllBuiltInTools.Should().Contain(DocumentTools).And.HaveCount(8);

        foreach (var tool in refused)
        {
            var result = await client.CallToolAsync(tool, new Dictionary<string, object?> { ["id"] = 3 });

            result.IsError.Should().BeTrue(tool);
            HostEndpointDispatchTests.Text(result).Should().Be(McpDocumentAudienceFilter.RefusalMessage, tool);
        }

        host.AuditLogs.Should().HaveCount(refused.Length);
        host.AuditLogs.Should().OnlyContain(x => x.ErrorMessage == McpDocumentAudienceFilter.RefusalMessage);
    }

    [Test]
    public async Task AProjectCaller_StillReachesTheHostsTools()
    {
        await using var host = await StartHostAsync(DocumentAudience.Project);
        await using var client = await ConnectAsync(host);

        var result = await client.CallToolAsync("api_thing_by_id", new Dictionary<string, object?> { ["id"] = 3 });

        result.IsError.Should().NotBe(true, HostEndpointDispatchTests.Text(result));
    }

    // A host's own request principal that leaves the audience out would make the tools serve the project.
    [Test]
    public async Task ADocumentTool_IsRefused_WhenTheToolsWouldServeMoreThanTheCredential([Values("search", "get_documentation", "get_context")] string tool)
    {
        var reached = false;
        var handler = McpDocumentAudienceFilter.CreateCallToolFilter()((_, _) =>
        {
            reached = true;

            return ValueTask.FromResult(new CallToolResult());
        });

        foreach (var (audiences, passes) in new[] { (TestAudiences.Project, false), (TestAudiences.Of(DocumentAudience.SignedIn), false), (TestAudiences.Of(DocumentAudience.Public), true) })
        {
            reached = false;
            var context = new RequestContext<CallToolRequestParams>(Mock.Of<McpServer>(), new JsonRpcRequest { Method = "tools/call" }, new CallToolRequestParams { Name = tool })
            {
                Services = new ServiceCollection().AddLogging().AddSingleton(audiences).BuildServiceProvider(),
                User = Caller("Public"),
                MatchedPrimitive = BuiltInTool(tool)
            };

            await handler(context, CancellationToken.None);

            reached.Should().Be(passes);
        }
    }

    // A host that leaves a built-in tool out and serves its own under that name, from the tool collection or from handlers.
    [Test]
    public async Task AHostsOwnToolNamedLikeADocumentTool_IsNeitherListedNorCalled([Values] bool fromHandlers)
    {
        var ran = 0;
        var own = McpServerTool.Create(() => ++ran, new McpServerToolCreateOptions { Name = "search" });
        void Serve(IServiceCollection services)
        {
            services.PostConfigure<McpServerOptions>(x =>
            {
                x.ToolCollection!.Remove(x.ToolCollection.Single(y => y.ProtocolTool.Name == "search"));
                if (!fromHandlers)
                {
                    x.ToolCollection.Add(own);

                    return;
                }

                var list = x.Handlers.ListToolsHandler;
                x.Handlers.ListToolsHandler = async (request, cancellationToken) =>
                {
                    var result = list == null ? new ListToolsResult() : await list(request, cancellationToken);
                    result.Tools = [.. result.Tools ?? [], own.ProtocolTool];

                    return result;
                };
                x.Handlers.CallToolHandler = (request, cancellationToken) => own.InvokeAsync(request, cancellationToken);
            });
        }

        await using var narrow = await StartHostAsync(DocumentAudience.Public, Serve);
        await using var narrowClient = await ConnectAsync(narrow);
        await using var wide = await StartHostAsync(DocumentAudience.Project, Serve);
        await using var wideClient = await ConnectAsync(wide);

        var listed = await narrowClient.ListToolsAsync();
        var refused = await narrowClient.CallToolAsync("search");

        listed.Select(x => x.Name).Should().BeEquivalentTo("get_context", "get_documentation");
        refused.IsError.Should().BeTrue();
        HostEndpointDispatchTests.Text(refused).Should().Be(McpDocumentAudienceFilter.RefusalMessage);
        ran.Should().Be(0);
        narrow.AuditLogs.Should().ContainSingle().Which.ErrorMessage.Should().Be(McpDocumentAudienceFilter.RefusalMessage);

        // The same host serves it to a caller of the project, so the refusal is the filter's.
        (await wideClient.ListToolsAsync()).Select(x => x.Name).Should().Contain("search");
        await wideClient.CallToolAsync("search");
        ran.Should().Be(1);
    }

    [TestCase("tools/list", true)]
    [TestCase("tools/call", true)]
    [TestCase("initialize", true)]
    [TestCase("ping", true)]
    [TestCase("logging/setLevel", true)]
    [TestCase("server/discover", true)]
    [TestCase("resources/list", false)]
    [TestCase("resources/read", false)]
    [TestCase("resources/templates/list", false)]
    [TestCase("resources/subscribe", false)]
    [TestCase("prompts/list", false)]
    [TestCase("prompts/get", false)]
    [TestCase("completion/complete", false)]
    [TestCase("anything/else", false)]
    public async Task OtherRequestsOfTheProtocol_AreRefused(string method, bool passes)
    {
        foreach (var audience in new[] { "SignedIn", "Public" })
        {
            var reached = false;
            var handler = McpScopeMessageFilter.Create()((_, _) =>
            {
                reached = true;

                return Task.CompletedTask;
            });
            var audit = new RecordingSecurityAudit();
            await using var services = new ServiceCollection()
                .AddLogging()
                .AddSingleton(TestAudiences.Project)
                .AddSingleton<ISecurityAuditRecorder>(audit)
                .AddSingleton(TestProjectAccess.Actors())
                .AddScoped<DocumentAudienceRefusals>()
                .BuildServiceProvider();
            var context = new MessageContext(Mock.Of<McpServer>(), new JsonRpcRequest { Method = method })
            {
                Services = services,
                User = Caller(audience)
            };

            var act = () => handler(context, CancellationToken.None);

            if (passes)
            {
                await act();
            }
            else
            {
                (await act.Should().ThrowAsync<McpProtocolException>()).Which.Message.Should().Be(McpDocumentAudienceFilter.RefusalMessage);
            }

            reached.Should().Be(passes);
            audit.Events.Select(x => x.Action).Should().Equal(passes ? [] : [SecurityAuditActions.DocumentAudienceRefused]);
            audit.Events.Where(x => !x.DetailsJson!.Contains($"\"maxDocumentAudience\":\"{audience}\"")).Should().BeEmpty("the credential is narrower than the host's resolver says");
        }
    }

    [Test]
    public async Task GetContext_NamesTheProjectAndTheCallersDocuments_AndNothingElse([Values(DocumentAudience.SignedIn, DocumentAudience.Public)] DocumentAudience audience)
    {
        var result = await GetContextAsync(audience);

        var text = Text(result);
        text.Should().StartWith($"# Project: Finance\n\n**Imported documents:** {(audience == DocumentAudience.Public ? 1 : 2)}\n");
        AssertServed(text, audience);
        text.Should().NotContain("internal description").And.NotContain("Data sources").And.NotContain("tools:").And.NotContain("Repositor");
        Audited().ErrorMessage.Should().BeNull();
    }

    [Test]
    public async Task GetContext_AsAgentsMd_IsRefused([Values(DocumentAudience.SignedIn, DocumentAudience.Public)] DocumentAudience audience)
    {
        var result = await GetContextAsync(audience, format: "agents_md");

        AssertRefused(result, ToolHelper.DocumentsOnlyMessage);
    }

    [Test]
    public async Task GetDocumentation_ListsTheCallersDocuments_AndDoesNotSayWhetherOthersExist([Values(DocumentAudience.SignedIn, DocumentAudience.Public)] DocumentAudience audience)
    {
        var listing = Text(await GetDocumentationAsync(audience));
        _store.Documents.Clear();
        var empty = Text(await GetDocumentationAsync(audience));

        AssertServed(listing, audience);
        empty.Should().Be("This project has no imported documents for this audience.");
    }

    [Test]
    public async Task GetDocumentation_ReadsADocumentOfTheCallersAudience_AndAnotherLooksMissing([Values(DocumentAudience.SignedIn, DocumentAudience.Public)] DocumentAudience audience)
    {
        var own = Text(await GetDocumentationAsync(audience, document: "Public.md"));
        var hidden = await GetDocumentationAsync(audience, document: "Project.md");
        var missing = await GetDocumentationAsync(audience, document: "none.md");

        own.Should().Contain("text for Public");
        hidden.IsError.Should().BeTrue();
        Text(hidden).Should().Be(Text(missing).Replace("none.md", "Project.md", StringComparison.Ordinal));
    }

    [TestCase("warehouse", null, null)]
    [TestCase("warehouse", "orders", null)]
    [TestCase(null, "orders", null)]
    [TestCase(null, null, "sales")]
    public async Task GetDocumentation_OfADataSource_IsRefused(string? dataSource, string? table, string? schema)
    {
        foreach (var audience in new[] { DocumentAudience.SignedIn, DocumentAudience.Public })
        {
            ForgetAudit();
            var result = await GetDocumentationAsync(audience, dataSource: dataSource, table: table, schema: schema);

            AssertRefused(result, ToolHelper.DocumentsOnlyMessage);
        }
    }

    // What a scope serves is DocumentAudienceTests' subject; here, that the tool passes the caller's.
    [TestCase(DocumentAudience.Project, null, DocumentAudience.Project)]
    [TestCase(DocumentAudience.Project, "signed_in", DocumentAudience.SignedIn)]
    [TestCase(DocumentAudience.Project, "public", DocumentAudience.Public)]
    [TestCase(DocumentAudience.SignedIn, null, DocumentAudience.SignedIn)]
    [TestCase(DocumentAudience.SignedIn, " PUBLIC ", DocumentAudience.Public)]
    [TestCase(DocumentAudience.Public, null, DocumentAudience.Public)]
    [TestCase(DocumentAudience.Public, "public", DocumentAudience.Public)]
    public async Task Search_ServesTheResolvedAudience(DocumentAudience highest, string? requested, DocumentAudience served)
    {
        var knowledge = new Mock<IKnowledgeGraphService>(MockBehavior.Strict);
        knowledge
            .Setup(x => x.SearchProjectAsync("refunds", ProjectId, DocumentAudienceScope.Of(served), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var result = await SearchAsync(knowledge, highest, requested);

        result.IsError.Should().NotBe(true, Text(result));
        knowledge.VerifyAll();
    }

    [TestCase(DocumentAudience.SignedIn, "project")]
    [TestCase(DocumentAudience.Public, "project")]
    [TestCase(DocumentAudience.Public, "signed_in")]
    public async Task AWiderAudience_IsRefusedAndAudited_ByEveryDocumentTool(DocumentAudience highest, string requested)
    {
        var knowledge = new Mock<IKnowledgeGraphService>(MockBehavior.Strict);
        Func<Task<CallToolResult>>[] calls =
        [
            () => SearchAsync(knowledge, highest, requested),
            () => GetDocumentationAsync(highest, requested: requested),
            () => GetDocumentationAsync(highest, requested: requested, document: "Public.md"),
            () => GetContextAsync(highest, requested: requested),
            () => GetContextAsync(highest, requested: requested, format: "agents_md")
        ];

        foreach (var call in calls)
        {
            ForgetAudit();

            AssertRefused(await call(), DocumentAudienceResolver.WiderThanAllowedMessage);
        }
    }

    // A host's own resolver may narrow what a call is served, never widen it: not past its highest audience, which the filter
    // in front compares with the credential, and not past the audience the call names.
    [Test]
    public void AResolvedAudience_IsServed_OnlyWithinTheHighestAndTheRequestedOne(
        [Values] DocumentAudience highest,
        [Values(null, DocumentAudience.Project, DocumentAudience.SignedIn, DocumentAudience.Public)] DocumentAudience? requested,
        [Values] DocumentAudience resolved)
    {
        var withinHighest = DocumentAudienceScope.Of(highest).Allows(resolved);
        var withinRequested = requested == null || DocumentAudienceScope.Of(requested.Value).Allows(resolved);
        var expected = withinHighest
            ? withinRequested ? null : ToolHelper.WiderThanRequestedMessage
            : DocumentAudienceResolver.WiderThanAllowedMessage;

        var error = ToolHelper.ResolveAudience(HostsResolver(highest, resolved), Name(requested), out var served);

        error.Should().Be(expected);
        served.Audience.Should().Be(expected == null ? resolved : DocumentAudience.Public);
    }

    [TestCase(DocumentAudience.SignedIn, DocumentAudience.Public)]
    [TestCase(DocumentAudience.Project, DocumentAudience.Public)]
    [TestCase(DocumentAudience.Project, DocumentAudience.SignedIn)]
    public async Task AHostsResolver_ThatWidensARequestedAudience_IsRefusedAndAudited_ByEveryDocumentTool(DocumentAudience highest, DocumentAudience requested)
    {
        var hosts = HostsResolver(highest, highest);
        var knowledge = new Mock<IKnowledgeGraphService>(MockBehavior.Strict);
        Func<Task<CallToolResult>>[] calls =
        [
            () => SearchAsync(knowledge, highest, Name(requested), hosts),
            () => GetDocumentationAsync(highest, requested: Name(requested), hosts: hosts),
            () => GetDocumentationAsync(highest, requested: Name(requested), document: "Public.md", hosts: hosts),
            () => GetContextAsync(highest, requested: Name(requested), hosts: hosts),
            () => GetContextAsync(highest, requested: Name(requested), format: "agents_md", hosts: hosts)
        ];

        foreach (var call in calls)
        {
            ForgetAudit();

            AssertRefused(await call(), ToolHelper.WiderThanRequestedMessage);
        }
    }

    [Test]
    public async Task AHostsResolver_MayNarrowARequestedAudience()
    {
        var result = await GetDocumentationAsync(DocumentAudience.SignedIn, requested: "signed_in", hosts: HostsResolver(DocumentAudience.SignedIn, DocumentAudience.Public));

        AssertServed(Text(result), DocumentAudience.Public);
    }

    [TestCase("everyone")]
    [TestCase("0")]
    [TestCase("SignedIn")]
    public async Task AnUnknownAudience_IsRefused_ForAProjectCallerToo(string requested)
    {
        foreach (var highest in Enum.GetValues<DocumentAudience>())
        {
            ForgetAudit();

            AssertRefused(await GetContextAsync(highest, requested: requested), "audience must be 'project', 'signed_in' or 'public'.");
        }
    }

    // A project caller who asks for a narrower audience gets what that audience gets.
    [Test]
    public async Task AProjectCaller_AskingForThePublic_GetsPublicDocumentsOnly()
    {
        var context = Text(await GetContextAsync(DocumentAudience.Project, requested: "public"));
        var listing = Text(await GetDocumentationAsync(DocumentAudience.Project, requested: "public"));
        var tables = await GetDocumentationAsync(DocumentAudience.Project, requested: "public", dataSource: "warehouse");

        AssertServed(context, DocumentAudience.Public);
        AssertServed(listing, DocumentAudience.Public);
        tables.IsError.Should().BeTrue();
    }

    private static void AssertServed(string text, DocumentAudience audience)
    {
        text.Should().Contain("Public.md");
        text.Contains("SignedIn.md", StringComparison.Ordinal).Should().Be(audience == DocumentAudience.SignedIn);
        text.Should().NotContain("Project.md");
    }

    private void AssertRefused(CallToolResult result, string message)
    {
        result.IsError.Should().BeTrue();
        Text(result).Should().Be(message);
        Audited().ErrorMessage.Should().Be(message);
    }

    private McpAuditLog Audited() => _audit.ListFor<McpAuditLog>().Should().ContainSingle().Subject;

    private void ForgetAudit() => _audit.ListFor<McpAuditLog>().Clear();

    private Task<CallToolResult> SearchAsync(Mock<IKnowledgeGraphService> knowledge, DocumentAudience highest, string? requested, IDocumentAudienceResolver? hosts = null)
    {
        var recorder = Recorder();
        var tool = new ProjectSearchTool(knowledge.Object, ProjectContext(), hosts ?? TestAudiences.Of(highest), recorder);

        return TestToolCalls.InvokeAsync(recorder, () => tool.ExecuteAsync("refunds", audience: requested, cancellationToken: CancellationToken.None));
    }

    // Strict services: a narrow call that asked for generated documentation, data sources, tools or the brief would throw.
    private Task<CallToolResult> GetDocumentationAsync(
        DocumentAudience highest,
        string? requested = null,
        string? document = null,
        string? dataSource = null,
        string? table = null,
        string? schema = null,
        IDocumentAudienceResolver? hosts = null)
    {
        var recorder = Recorder();
        var tool = new ProjectGetDocumentationTool(
            new Mock<IKnowledgeGraphService>(MockBehavior.Strict).Object,
            new Mock<IProjectDocumentationService>(MockBehavior.Strict).Object,
            _store.Factory().Object,
            ProjectContext(),
            hosts ?? TestAudiences.Of(highest),
            SettingsProviderMock.Create().Object,
            recorder);

        return TestToolCalls.InvokeAsync(
            recorder,
            () => tool.ExecuteAsync(datasource_name: dataSource, table_name: table, schema_name: schema, document: document, audience: requested, cancellationToken: CancellationToken.None));
    }

    private Task<CallToolResult> GetContextAsync(DocumentAudience highest, string? requested = null, string? format = null, IDocumentAudienceResolver? hosts = null)
    {
        var recorder = Recorder();
        var tool = new GetContextTool(
            new Mock<IKnowledgeGraphService>(MockBehavior.Strict).Object,
            _store.Factory().Object,
            new Mock<IProjectBriefService>(MockBehavior.Strict).Object,
            ProjectContext(),
            hosts ?? TestAudiences.Of(highest),
            recorder,
            new Mock<IHostEndpointToolOverview>(MockBehavior.Strict).Object);

        return TestToolCalls.InvokeAsync(recorder, () => tool.ExecuteAsync(format: format, audience: requested, cancellationToken: CancellationToken.None));
    }

    private static IDocumentAudienceResolver HostsResolver(DocumentAudience highest, DocumentAudience resolved)
    {
        return Mock.Of<IDocumentAudienceResolver>(x =>
            x.Highest == DocumentAudienceScope.Of(highest)
            && x.Resolve(It.IsAny<DocumentAudience?>()) == DocumentAudienceScope.Of(resolved));
    }

    private static string? Name(DocumentAudience? audience) =>
        audience switch
        {
            null => null,
            DocumentAudience.Project => "project",
            DocumentAudience.SignedIn => "signed_in",
            _ => "public"
        };

    private McpToolCallRecorder Recorder()
    {
        return TestToolCalls.Recorder(new McpAuditService(_audit.Factory().Object, SettingsProviderMock.Create().Object, new HttpContextAccessor(), Options.Create(new McpDeploymentOptions()), NullLogger<McpAuditService>.Instance, new McpAuditOutcome(), Options.Create(new BeaconTelemetryOptions()), NullLoggerFactory.Instance, TestMcpAudit.ContentHasher, new McpStatementLog()));
    }

    private static McpProjectContext ProjectContext() => new() { UserId = 1, ApiKeyId = 9, AllowedProjectIds = [ProjectId] };

    private static string Text(CallToolResult result) => result.Content.OfType<TextContentBlock>().First().Text;

    private static ClaimsPrincipal Caller(string audience)
    {
        return new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, "7"),
                new Claim(McpCallerClaimTypes.AuthMethod, McpCallerClaimTypes.ApiKeyAuthMethod),
                new Claim(McpCallerClaimTypes.ApiKeyId, "3"),
                new Claim(McpCallerClaimTypes.Scope, "Execute"),
                new Claim(McpCallerClaimTypes.AllowedProjects, "[5]"),
                new Claim(McpCallerClaimTypes.MaxDocumentAudience, audience)
            ],
            "ApiKey"));
    }

    private static McpServerTool BuiltInTool(string name)
    {
        var services = new ServiceCollection();
        services.AddMcpServer().WithTools<ProjectSearchTool>().WithTools<ProjectGetDocumentationTool>().WithTools<GetContextTool>();

        return services.BuildServiceProvider().GetServices<McpServerTool>().Single(x => x.ProtocolTool.Name == name);
    }

    private static Task<HostEndpointTestHost> StartHostAsync(DocumentAudience audience, Action<IServiceCollection>? services = null)
    {
        var caller = new McpCaller(
            McpCallerKind.System,
            "site",
            HostEndpointTestHost.CallerHash,
            null,
            [HostEndpointTestHost.ProjectId],
            McpCallerScope.Execute,
            [HostEndpointTestClaims.Permission(HostEndpointTestHost.ViewThings)])
        {
            MaxDocumentAudience = audience
        };

        return HostEndpointTestHost.StartAsync(
            services: services,
            withMcpServer: true,
            beforeMcp: x => x.Use(async (context, next) =>
            {
                context.User = HostEndpointTestHost.McpPrincipal(caller);
                context.Items[typeof(McpCaller)] = caller;
                await next(context);
            }));
    }

    private static async Task<McpClient> ConnectAsync(HostEndpointTestHost host)
    {
        var httpClient = host.App.GetTestClient();
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(httpClient.BaseAddress!, McpDiscoveryPaths.McpPath),
                TransportMode = HttpTransportMode.StreamableHttp
            },
            httpClient,
            NullLoggerFactory.Instance,
            ownsHttpClient: true);

        return await McpClient.CreateAsync(transport);
    }
}
