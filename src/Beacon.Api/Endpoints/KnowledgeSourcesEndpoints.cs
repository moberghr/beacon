using Beacon.Api.Authentication;
using Beacon.Core;
using Beacon.Core.Authorization;
using Beacon.Core.BackgroundTasks;
using Beacon.Core.Configuration;
using Beacon.Core.Data.Enums;
using Beacon.Core.Handlers.KnowledgeSources;
using Warp.Core.Handlers;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace Beacon.Api.Endpoints;

/// <summary>
/// The knowledge-source routes: Confluence sites a project imports pages from, mapped only while
/// <c>Beacon:KnowledgeSources:Enabled</c> is on, push sources external systems write documents to, mapped only while
/// <c>Beacon:KnowledgeSources:Push:Enabled</c> is, question-and-answer pairs a project's curators write, mapped only
/// while <c>Beacon:KnowledgeSources:QuestionAnswers:Enabled</c> is, the gaps and pairs suggested to those curators, mapped only
/// while <c>Beacon:KnowledgeSources:Suggestions:Enabled</c> is too, upload sources a DataSourceAdmin uploads files to, mapped
/// only while <c>Beacon:KnowledgeSources:Upload:Enabled</c> is, public websites, mapped only while
/// <c>Beacon:KnowledgeSources:Website:Enabled</c> is, the sync routes of the types that read a site, and the list, disable, audience and remove routes they share. Readers of a
/// project list its sources and read a sync's state; managing a source needs the DataSourceAdmin permission here and
/// Curate in the project in the handler; documents are written only with an API key their push source names. The stored
/// credentials are never returned.
/// </summary>
internal static class KnowledgeSourcesEndpoints
{
    // What a multipart body holds besides the file: its boundaries, headers and the replace field.
    private const int MultipartOverheadBytes = 64 * 1024;

    public static RouteGroupBuilder MapKnowledgeSourcesEndpoints(this RouteGroupBuilder group, KnowledgeSourceOptions options)
    {
        if (!options.AnyEnabled)
        {
            return group;
        }

        var projectSources = group.MapGroup("/projects/{projectId:int}/knowledge-sources").WithTags("KnowledgeSources");
        var sources = group.MapGroup("/knowledge-sources").WithTags("KnowledgeSources");

        projectSources.MapGet("/", ([AsParameters] GetKnowledgeSourcesQuery query, IMediator m, CancellationToken ct) => m.Send(query, ct))
            .WithName("GetKnowledgeSources");

        // Disables a source (its syncs read nothing; its documents stay) or enables it again.
        sources.MapPut("/{id:int}/enabled", (int id, SetKnowledgeSourceEnabledBody body, IMediator m, CancellationToken ct) =>
                m.Send(new SetKnowledgeSourceStateCommand(id, body.Enabled), ct))
            .WithName("SetKnowledgeSourceState")
            .RequireBeaconPermission(BeaconPermissions.DataSourceAdminPolicy);

        // Changes whom all of a source's documents are for, from the next retrieval on.
        sources.MapPut("/{id:int}/audience", (int id, SetKnowledgeSourceAudienceBody body, IMediator m, CancellationToken ct) =>
                m.Send(new SetKnowledgeSourceAudienceCommand(id, body.Audience, body.ExpectedAudience), ct))
            .WithName("SetKnowledgeSourceAudience")
            .RequireBeaconPermission(BeaconPermissions.DataSourceAdminPolicy);

        // Removes a source: archived, credentials replaced, its documents wiped with their chunks and vectors. 204; 409 while a
        // sync of it is queued or running.
        sources.MapDelete("/{id:int}", async (int id, IMediator m, CancellationToken ct) =>
            {
                await m.Send(new RemoveKnowledgeSourceCommand(id), ct);
                return TypedResults.NoContent();
            })
            .WithName("RemoveKnowledgeSource")
            .RequireBeaconPermission(BeaconPermissions.DataSourceAdminPolicy);

        if (options.Enabled)
        {
            MapConfluence(projectSources, sources);
        }

        if (options.Website.Enabled)
        {
            MapWebsites(group);
        }

        if (options.ReachesSites)
        {
            MapSyncs(sources);
        }

        if (options.Push.Enabled)
        {
            MapPush(group);
        }

        if (options.QuestionAnswers.Enabled)
        {
            MapQuestionAnswers(group);
        }

        // Startup refuses suggestions without pairs; a host that built the options itself gets no route either.
        if (options.Suggestions.Enabled && options.QuestionAnswers.Enabled)
        {
            MapSuggestions(group);
        }

        if (options.Upload.Enabled)
        {
            MapUploads(group, options.Upload);
        }

        return group;
    }

    private static void MapConfluence(RouteGroupBuilder projectSources, RouteGroupBuilder sources)
    {
        projectSources.MapPost("/", (int projectId, KnowledgeSourceBody body, IMediator m, CancellationToken ct) =>
                m.Send(
                    new CreateKnowledgeSourceCommand(
                        projectId,
                        body.Name,
                        body.BaseUrl,
                        body.SpaceKeys,
                        body.LabelFilter,
                        body.RootPageId,
                        body.Email ?? string.Empty,
                        body.ApiToken ?? string.Empty),
                    ct))
            .WithName("CreateKnowledgeSource")
            .RequireBeaconPermission(BeaconPermissions.DataSourceAdminPolicy);

        // Both credentials empty keep the stored ones; a site on another host needs them again.
        sources.MapPut("/{id:int}", (int id, KnowledgeSourceBody body, IMediator m, CancellationToken ct) =>
                m.Send(
                    new UpdateKnowledgeSourceCommand(
                        id,
                        body.Name,
                        body.BaseUrl,
                        body.SpaceKeys,
                        body.LabelFilter,
                        body.RootPageId,
                        body.Email,
                        body.ApiToken),
                    ct))
            .WithName("UpdateKnowledgeSource")
            .RequireBeaconPermission(BeaconPermissions.DataSourceAdminPolicy);

        // One authenticated call to the site; saves nothing and answers a status code only. Every field left out tests the
        // stored value.
        sources.MapPost("/{id:int}/test", (int id, TestKnowledgeSourceBody body, IMediator m, CancellationToken ct) =>
                m.Send(new TestKnowledgeSourceCommand(id, body.BaseUrl, body.SpaceKeys, body.Email, body.ApiToken), ct))
            .WithName("TestKnowledgeSource")
            .RequireBeaconPermission(BeaconPermissions.DataSourceAdminPolicy);
    }

    // Public pages only: no credentials anywhere.
    private static void MapWebsites(RouteGroupBuilder group)
    {
        group.MapPost("/projects/{projectId:int}/website-sources", (int projectId, WebsiteSourceBody body, IMediator m, CancellationToken ct) =>
                m.Send(new CreateWebsiteSourceCommand(projectId, body.Name, body.BaseUrl, body.Mode), ct))
            .WithName("CreateWebsiteSource")
            .WithTags("KnowledgeSources")
            .RequireBeaconPermission(BeaconPermissions.DataSourceAdminPolicy);

        var sources = group.MapGroup("/website-sources").WithTags("KnowledgeSources");

        sources.MapPut("/{id:int}", (int id, WebsiteSourceBody body, IMediator m, CancellationToken ct) =>
                m.Send(new UpdateWebsiteSourceCommand(id, body.Name, body.BaseUrl, body.Mode), ct))
            .WithName("UpdateWebsiteSource")
            .RequireBeaconPermission(BeaconPermissions.DataSourceAdminPolicy);

        // Asks the site for its robots.txt and the address; saves nothing and answers a status code only.
        sources.MapPost("/{id:int}/test", (int id, TestWebsiteSourceBody body, IMediator m, CancellationToken ct) =>
                m.Send(new TestWebsiteSourceCommand(id, body.BaseUrl, body.Mode), ct))
            .WithName("TestWebsiteSource")
            .RequireBeaconPermission(BeaconPermissions.DataSourceAdminPolicy);
    }

    // Shared by Confluence and websites; the handler checks the lock of the source's own type.
    private static void MapSyncs(RouteGroupBuilder sources)
    {
        // Starts a sync as a background task: 202 with the task (its job id correlates JobStatusChanged), read below.
        sources.MapPost("/{id:int}/syncs", async (int id, IMediator m, CancellationToken ct) =>
            {
                var ticket = await m.Send(new StartKnowledgeSourceSyncCommand(id), ct);
                return TypedResults.Accepted($"/beacon/api/knowledge-sources/{id}/syncs/{ticket.TaskId}", ticket);
            })
            .WithName("StartKnowledgeSourceSync")
            .RequireBeaconPermission(BeaconPermissions.DataSourceAdminPolicy);

        sources.MapGet("/{id:int}/syncs/{taskId:int}", async Task<Results<Ok<BackgroundTaskStatus>, NotFound>> (int id, int taskId, IMediator m, CancellationToken ct) =>
            {
                var status = await m.Send(new GetKnowledgeSourceSyncQuery(id, taskId), ct);
                return status is null ? TypedResults.NotFound() : TypedResults.Ok(status);
            })
            .WithName("GetKnowledgeSourceSync");
    }

    // Sources are managed here by a signed-in DataSourceAdmin; documents are written only with an API key the source names.
    private static void MapPush(RouteGroupBuilder group)
    {
        group.MapPost("/projects/{projectId:int}/push-sources", (int projectId, CreatePushSourceBody body, IMediator m, CancellationToken ct) =>
                m.Send(new CreatePushSourceCommand(projectId, body.Name, body.Key, body.ApiKeyIds), ct))
            .WithName("CreatePushSource")
            .WithTags("KnowledgeSources")
            .RequireBeaconPermission(BeaconPermissions.DataSourceAdminPolicy);

        group.MapPut("/push-sources/{id:int}", (int id, UpdatePushSourceBody body, IMediator m, CancellationToken ct) =>
                m.Send(new UpdatePushSourceCommand(id, body.Name, body.ApiKeyIds), ct))
            .WithName("UpdatePushSource")
            .WithTags("KnowledgeSources")
            .RequireBeaconPermission(BeaconPermissions.DataSourceAdminPolicy);

        var documents = group.MapGroup("/projects/{projectId:int}/documents/{sourceKey}").WithTags("KnowledgeSources");

        // The path is optional in the binding only: a request without one is refused by the path rule (400).
        documents.MapPut("/{**path}", (int projectId, string sourceKey, string? path, PushDocumentBody body, IMediator m, CancellationToken ct) =>
                m.Send(new PushDocumentCommand(projectId, sourceKey, path ?? string.Empty, body.Title, body.Content, body.Link), ct))
            .WithName("PushDocument");

        // 204; 404 when the source holds no live document at the path.
        documents.MapDelete("/{**path}", async (int projectId, string sourceKey, string? path, IMediator m, CancellationToken ct) =>
            {
                await m.Send(new ArchivePushedDocumentCommand(projectId, sourceKey, path ?? string.Empty), ct);
                return TypedResults.NoContent();
            })
            .WithName("ArchivePushedDocument");
    }

    // Curate in the project (its handlers' project check) is the whole access rule: a curator needs no DataSourceAdmin.
    private static void MapQuestionAnswers(RouteGroupBuilder group)
    {
        var pairs = group.MapGroup("/projects/{projectId:int}/question-answers").WithTags("KnowledgeSources");

        pairs.MapGet("/", ([AsParameters] GetQuestionAnswersQuery query, IMediator m, CancellationToken ct) => m.Send(query, ct))
            .WithName("GetQuestionAnswers")
            .ServesImportedDocuments();

        pairs.MapPost("/", (int projectId, QuestionAnswerBody body, IMediator m, CancellationToken ct) =>
                m.Send(new CreateQuestionAnswerCommand(projectId, body.Question, body.Answer, body.Link), ct))
            .WithName("CreateQuestionAnswer");

        pairs.MapPut("/{documentId:int}", (int projectId, int documentId, QuestionAnswerBody body, IMediator m, CancellationToken ct) =>
                m.Send(new UpdateQuestionAnswerCommand(projectId, documentId, body.Question, body.Answer, body.Link), ct))
            .WithName("UpdateQuestionAnswer");

        // 204; the pair is archived: agents no longer get it.
        pairs.MapDelete("/{documentId:int}", async (int projectId, int documentId, IMediator m, CancellationToken ct) =>
            {
                await m.Send(new DeleteQuestionAnswerCommand(projectId, documentId), ct);
                return TypedResults.NoContent();
            })
            .WithName("DeleteQuestionAnswer");
    }

    // Anyone who reads the project submits (an API key or bearer token needs the Execute scope), and is never told what was
    // submitted before; only a curator (Curate, in the handlers' project check) sees and decides what waits.
    private static void MapSuggestions(RouteGroupBuilder group)
    {
        // 204, also when the gap already waits and only its count grew.
        group.MapPost("/projects/{projectId:int}/knowledge-gaps", async (int projectId, KnowledgeGapBody body, IMediator m, CancellationToken ct) =>
            {
                await m.Send(new ReportKnowledgeGapCommand(projectId, body.Question), ct);
                return TypedResults.NoContent();
            })
            .WithName("ReportKnowledgeGap")
            .WithTags("KnowledgeSources")
            .AllowViewerAccess();

        var suggestions = group.MapGroup("/projects/{projectId:int}/knowledge-suggestions").WithTags("KnowledgeSources");

        suggestions.MapPost("/", async (int projectId, QuestionAnswerBody body, IMediator m, CancellationToken ct) =>
            {
                await m.Send(new SuggestQuestionAnswerCommand(projectId, body.Question, body.Answer, body.Link), ct);
                return TypedResults.NoContent();
            })
            .WithName("SuggestQuestionAnswer")
            .AllowViewerAccess();

        suggestions.MapGet("/", ([AsParameters] GetKnowledgeSuggestionsQuery query, IMediator m, CancellationToken ct) => m.Send(query, ct))
            .WithName("GetKnowledgeSuggestions");

        suggestions.MapPut("/{suggestionId:int}", async (int projectId, int suggestionId, KnowledgeSuggestionBody body, IMediator m, CancellationToken ct) =>
            {
                await m.Send(new UpdateKnowledgeSuggestionCommand(projectId, suggestionId, body.Question, body.Answer, body.Link), ct);
                return TypedResults.NoContent();
            })
            .WithName("UpdateKnowledgeSuggestion");

        // Makes a pair of the text sent, which the curator read and may have changed, and removes the suggestion.
        suggestions.MapPost("/{suggestionId:int}/accept", (int projectId, int suggestionId, QuestionAnswerBody body, IMediator m, CancellationToken ct) =>
                m.Send(new AcceptKnowledgeSuggestionCommand(projectId, suggestionId, body.Question, body.Answer, body.Link), ct))
            .WithName("AcceptKnowledgeSuggestion");

        suggestions.MapDelete("/{suggestionId:int}", async (int projectId, int suggestionId, IMediator m, CancellationToken ct) =>
            {
                await m.Send(new DismissKnowledgeSuggestionCommand(projectId, suggestionId), ct);
                return TypedResults.NoContent();
            })
            .WithName("DismissKnowledgeSuggestion");
    }

    // Managed and filled by a signed-in DataSourceAdmin; the documents are listed for readers of the project.
    private static void MapUploads(RouteGroupBuilder group, KnowledgeSourceUploadOptions options)
    {
        group.MapPost("/projects/{projectId:int}/upload-sources", (int projectId, CreateUploadSourceBody body, IMediator m, CancellationToken ct) =>
                m.Send(new CreateUploadSourceCommand(projectId, body.Name), ct))
            .WithName("CreateUploadSource")
            .WithTags("KnowledgeSources")
            .RequireBeaconPermission(BeaconPermissions.DataSourceAdminPolicy);

        var sources = group.MapGroup("/upload-sources").WithTags("KnowledgeSources");

        // Starts reading the file as a background task: 202 with the task, read below. The form is no parameter, so its body is
        // read only after the group's filters, the antiforgery check among them, and the source's own check, and only by a few
        // requests at a time.
        var maxBodyBytes = options.MaxFileBytes + MultipartOverheadBytes;
        sources.MapPost("/{id:int}/uploads", async Task<Results<Accepted<BackgroundTaskTicket>, StatusCodeHttpResult>> (int id, HttpRequest request, IMediator m, CancellationToken ct) =>
            {
                await request.HttpContext.RequestServices.GetRequiredService<UploadRequestCheck>().DemandAsync(id, ct);
                using var slot = DocumentUploadForm.TakeSlot();
                var (form, refused) = await DocumentUploadForm.ReadAsync(request, maxBodyBytes, ct);
                if (form == null)
                {
                    return TypedResults.StatusCode(refused);
                }

                var ticket = await m.Send(new UploadDocumentCommand(id, form.File.FileName, await form.BytesAsync(ct), form.Replace == true, form.ExpectedAudience), ct);
                return TypedResults.Accepted($"/beacon/api/upload-sources/{id}/uploads/{ticket.TaskId}", ticket);
            })
            .WithName("UploadDocument")
            .Accepts<DocumentUploadForm>("multipart/form-data")
            .WithBeaconRequestBodyLimit(maxBodyBytes)
            .RequireBeaconPermission(BeaconPermissions.DataSourceAdminPolicy);

        sources.MapGet("/{id:int}/uploads/{taskId:int}", async Task<Results<Ok<BackgroundTaskStatus>, NotFound>> (int id, int taskId, IMediator m, CancellationToken ct) =>
            {
                var status = await m.Send(new GetDocumentUploadQuery(id, taskId), ct);
                return status is null ? TypedResults.NotFound() : TypedResults.Ok(status);
            })
            .WithName("GetDocumentUpload");

        sources.MapGet("/{knowledgeSourceId:int}/documents", ([AsParameters] GetUploadedDocumentsQuery query, IMediator m, CancellationToken ct) => m.Send(query, ct))
            .WithName("GetUploadedDocuments")
            .ServesImportedDocuments();

        // 204; the document is archived and its text wiped: agents no longer get it.
        sources.MapDelete("/{id:int}/documents/{documentId:int}", async (int id, int documentId, IMediator m, CancellationToken ct) =>
            {
                await m.Send(new DeleteUploadedDocumentCommand(id, documentId), ct);
                return TypedResults.NoContent();
            })
            .WithName("DeleteUploadedDocument")
            .RequireBeaconPermission(BeaconPermissions.DataSourceAdminPolicy);
    }
}

/// <summary>A question on one line, its answer (Markdown) and an optional https link to where the answer comes from.</summary>
internal sealed record QuestionAnswerBody(string Question, string Answer, string? Link = null)
{
    // The compiler-generated ToString prints every member; what the curator wrote is printed redacted.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"Question = {RedactedPrint.Of(Question)}, Answer = {RedactedPrint.Of(Answer)}, Link = {RedactedPrint.Of(Link)}");

        return true;
    }
}

/// <summary>A question the project's knowledge did not answer.</summary>
internal sealed record KnowledgeGapBody(string Question)
{
    // The compiler-generated ToString prints every member; submitted text is printed redacted.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"Question = {RedactedPrint.Of(Question)}");

        return true;
    }
}

/// <summary>A waiting gap or suggestion as a curator edited it: a gap may stay without an answer.</summary>
internal sealed record KnowledgeSuggestionBody(string Question, string? Answer = null, string? Link = null)
{
    // The compiler-generated ToString prints every member; submitted text is printed redacted.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"Question = {RedactedPrint.Of(Question)}, Answer = {RedactedPrint.Of(Answer)}, Link = {RedactedPrint.Of(Link)}");

        return true;
    }
}

/// <summary>A new upload source: its name, unique among the project's live knowledge sources.</summary>
internal sealed record CreateUploadSourceBody(string Name);

/// <summary>
/// A new push source: its name, the key that names it in the push routes, and the ids of the API keys that may write to it
/// (each limited to this project, with the Execute scope).
/// </summary>
internal sealed record CreatePushSourceBody(string Name, string Key, List<int>? ApiKeyIds = null);

/// <summary>A push source's name and the whole list of API keys that may write to it: a key left out no longer may.</summary>
internal sealed record UpdatePushSourceBody(string Name, List<int> ApiKeyIds);

/// <summary>A pushed document: its title, its Markdown content and optionally an https link to where it lives.</summary>
internal sealed record PushDocumentBody(string Title, string Content, string? Link = null)
{
    // The compiler-generated ToString prints every member; what the caller wrote is printed redacted (§1.11).
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"Title = {RedactedPrint.Of(Title)}, Content = {RedactedPrint.Of(Content)}, Link = {RedactedPrint.Of(Link)}");

        return true;
    }
}

/// <summary>
/// A knowledge source's settings: its name, the Confluence site URL, the space keys it imports, optionally the labels a page
/// must carry (any of them) and the page below which it imports, and the account e-mail and API token. On create both
/// credentials are required; on update both empty keep the stored ones.
/// </summary>
internal sealed record KnowledgeSourceBody(
    string Name,
    string BaseUrl,
    List<string> SpaceKeys,
    List<string>? LabelFilter = null,
    string? RootPageId = null,
    string? Email = null,
    string? ApiToken = null)
{
    // The compiler-generated ToString prints every member; the site URL (§1.11, §1.18), the account e-mail and the token are printed redacted.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"Name = {Name}, BaseUrl = {RedactedPrint.Of(BaseUrl)}, SpaceKeys = {SpaceKeys}, LabelFilter = {LabelFilter}, RootPageId = {RootPageId}, Email = {RedactedPrint.Of(Email)}, ApiToken = {RedactedPrint.Of(ApiToken)}");

        return true;
    }
}

/// <summary>
/// A website source's settings: its name, its address (https) and how its pages are found: 1 following links from the address
/// and staying below it, 2 from the sitemap at the address.
/// </summary>
internal sealed record WebsiteSourceBody(string Name, string BaseUrl, WebsiteReadMode Mode)
{
    // The compiler-generated ToString prints every member; the address is printed redacted (§1.11, §1.18).
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"Name = {Name}, BaseUrl = {RedactedPrint.Of(BaseUrl)}, Mode = {Mode}");

        return true;
    }
}

/// <summary>What to test instead of the stored values: each left out (null) tests the stored one.</summary>
internal sealed record TestWebsiteSourceBody(string? BaseUrl = null, WebsiteReadMode? Mode = null)
{
    // The compiler-generated ToString prints every member; the address is printed redacted (§1.11, §1.18).
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"BaseUrl = {RedactedPrint.Of(BaseUrl)}, Mode = {Mode}");

        return true;
    }
}

/// <summary>Whether the knowledge source is enabled: false disables it, so its syncs read nothing.</summary>
internal sealed record SetKnowledgeSourceEnabledBody(bool Enabled);

/// <summary>Whom the source's documents are for: 0 Project, 1 SignedIn, 2 Public. Required.</summary>
internal sealed record SetKnowledgeSourceAudienceBody(DocumentAudience? Audience, DocumentAudience? ExpectedAudience);

/// <summary>
/// What to test instead of the stored values: each left out (null) tests the stored one; the credentials replace the
/// stored ones only when both are given, and a site on another host needs them.
/// </summary>
internal sealed record TestKnowledgeSourceBody(
    string? BaseUrl = null,
    List<string>? SpaceKeys = null,
    string? Email = null,
    string? ApiToken = null)
{
    // The compiler-generated ToString prints every member; the site URL (§1.11, §1.18), the account e-mail and the token are printed redacted.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"BaseUrl = {RedactedPrint.Of(BaseUrl)}, SpaceKeys = {SpaceKeys}, Email = {RedactedPrint.Of(Email)}, ApiToken = {RedactedPrint.Of(ApiToken)}");

        return true;
    }
}
