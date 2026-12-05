using Beacon.Api.Authentication;
using Beacon.Core;
using Beacon.Core.Authorization;
using Beacon.Core.BackgroundTasks;
using Beacon.Core.Handlers.KnowledgeSources;
using MediatR;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Beacon.Api.Endpoints;

/// <summary>
/// The knowledge-source routes (Confluence sites a project imports pages from). Mapped only while
/// <c>Beacon:KnowledgeSources:Enabled</c> is on. Readers of a project list its sources and read a sync's state; creating,
/// changing, disabling, testing and syncing one needs the DataSourceAdmin permission here and Curate in the project in the
/// handler. The stored credentials are never returned.
/// </summary>
internal static class KnowledgeSourcesEndpoints
{
    public static RouteGroupBuilder MapKnowledgeSourcesEndpoints(this RouteGroupBuilder group)
    {
        var projectSources = group.MapGroup("/projects/{projectId:int}/knowledge-sources").WithTags("KnowledgeSources");
        var sources = group.MapGroup("/knowledge-sources").WithTags("KnowledgeSources");

        projectSources.MapGet("/", ([AsParameters] GetKnowledgeSourcesQuery query, IMediator m, CancellationToken ct) => m.Send(query, ct))
            .WithName("GetKnowledgeSources");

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

        // Disables a source (its syncs read nothing; its documents stay) or enables it again.
        sources.MapPut("/{id:int}/enabled", (int id, SetKnowledgeSourceEnabledBody body, IMediator m, CancellationToken ct) =>
                m.Send(new SetKnowledgeSourceStateCommand(id, body.Enabled), ct))
            .WithName("SetKnowledgeSourceState")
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

        // One authenticated call to the site; saves nothing and answers a status code only. Every field left out tests the
        // stored value.
        sources.MapPost("/{id:int}/test", (int id, TestKnowledgeSourceBody body, IMediator m, CancellationToken ct) =>
                m.Send(new TestKnowledgeSourceCommand(id, body.BaseUrl, body.SpaceKeys, body.Email, body.ApiToken), ct))
            .WithName("TestKnowledgeSource")
            .RequireBeaconPermission(BeaconPermissions.DataSourceAdminPolicy);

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

        return group;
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

/// <summary>Whether the knowledge source is enabled: false disables it, so its syncs read nothing.</summary>
internal sealed record SetKnowledgeSourceEnabledBody(bool Enabled);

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
