using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.KnowledgeSources;
using Beacon.Core.Models;

namespace Beacon.Core.Handlers.KnowledgeSources;

/// <summary>
/// What the knowledge-source writes share: the deployment lock, the DataSourceAdmin permission read live (an Admin holds
/// it), and the input in the form a source stores it, checked by the rules a sync applies. A refusal names the rule, never
/// a value.
/// </summary>
internal static class KnowledgeSourceInput
{
    internal const string DataSourceAdminMessage = "Only a DataSourceAdmin (or an Admin) can add or change a knowledge source.";

    internal const string NameRequiredMessage = "A name is required.";

    internal const string NameTakenMessage = "Another knowledge source of this project already has this name.";

    internal const string LabelCommaMessage = "Each label must be a single label, without commas.";

    internal const string ScopeTooLongMessage = "The space keys, labels or root page id are too long to store.";

    internal const string PartialCredentialsMessage =
        "Enter both the account e-mail and the API token to replace the credentials, or leave both empty to keep the stored ones.";

    internal const string DisabledSourceMessage = "The knowledge source is disabled: enable it to test or sync it.";

    internal const string NotConfluenceMessage = "This knowledge source is not a Confluence site.";

    internal const string NotWebsiteMessage = "This knowledge source is not a website.";

    internal const string NotSyncedMessage = "Only a Confluence site or a website is synced: this knowledge source has no site to read.";

    internal const string WebsiteModeMessage = "Choose how the pages are found: 1 from a start address, 2 from a sitemap.";

    internal const string SyncActiveMessage = "A sync of this knowledge source is queued or running: remove it once the sync has finished.";

    internal const string UploadActiveMessage = "A file is being uploaded to this knowledge source: remove it once the upload has finished.";

    internal const string SiteChangeNeedsCredentialsMessage =
        "Enter the account e-mail and API token again when the site's host changes: stored credentials are never sent to another site.";

    internal static readonly string NameTooLongMessage = $"The name may be at most {ProjectKnowledgeSource.MaxNameLength} characters long.";

    /// <summary>Refuses while <c>Beacon:KnowledgeSources:Enabled</c> is off, whoever asks.</summary>
    public static void RequireEnabled(KnowledgeSourceOptions options)
    {
        if (!options.Enabled)
        {
            throw new KnowledgeSourceRefusedException(KnowledgeSourceHostPolicy.DisabledMessage);
        }
    }

    /// <summary>Refuses while no type of knowledge source is on, whoever asks; the source's own type is checked once it is read.</summary>
    public static void RequireAnyEnabled(KnowledgeSourceOptions options)
    {
        if (!options.AnyEnabled)
        {
            throw new KnowledgeSourceRefusedException(KnowledgeSourceHostPolicy.DisabledMessage);
        }
    }

    /// <summary>Refuses while the deployment lock of <paramref name="type"/> is off, whoever asks.</summary>
    public static void RequireEnabled(KnowledgeSourceOptions options, KnowledgeSourceType type)
    {
        if (!options.IsEnabled(type))
        {
            throw new KnowledgeSourceRefusedException(type switch
            {
                KnowledgeSourceType.Push => KnowledgeSourceHostPolicy.PushDisabledMessage,
                KnowledgeSourceType.QuestionAnswers => KnowledgeSourceHostPolicy.QuestionAnswersDisabledMessage,
                KnowledgeSourceType.Upload => KnowledgeSourceHostPolicy.UploadDisabledMessage,
                KnowledgeSourceType.Website => KnowledgeSourceHostPolicy.WebsiteDisabledMessage,
                _ => KnowledgeSourceHostPolicy.DisabledMessage
            });
        }
    }

    /// <summary>Refuses a source that is no Confluence site: it has no scope or credentials.</summary>
    public static void RequireConfluence(KnowledgeSourceType type)
    {
        if (type != KnowledgeSourceType.Confluence)
        {
            throw new InvalidOperationException(NotConfluenceMessage);
        }
    }

    public static void RequireWebsite(KnowledgeSourceType type)
    {
        if (type != KnowledgeSourceType.Website)
        {
            throw new InvalidOperationException(NotWebsiteMessage);
        }
    }

    /// <summary>Refuses a source of a type that has no site to sync.</summary>
    public static void RequireSynced(KnowledgeSourceType type)
    {
        if (type is not (KnowledgeSourceType.Confluence or KnowledgeSourceType.Website))
        {
            throw new InvalidOperationException(NotSyncedMessage);
        }
    }

    /// <summary>A website's read mode, refused when it is none of the known ones.</summary>
    public static WebsiteReadMode Mode(WebsiteReadMode mode)
    {
        return Enum.IsDefined(mode) ? mode : throw new BeaconValidationException(WebsiteModeMessage);
    }

    /// <summary>The caller, after checking it holds DataSourceAdmin now (403 otherwise, logged by ids).</summary>
    public static async Task<BeaconActor> RequireDataSourceAdminAsync(
        IBeaconActorAccessor actorAccessor,
        IBeaconPermissionAccessor permissionAccessor,
        int? knowledgeSourceId,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var actor = await actorAccessor.GetCurrentAsync(cancellationToken);
        var permissions = await permissionAccessor.GetCurrentAsync(cancellationToken);
        if (!permissions.Holds(BeaconPermissions.DataSourceAdmin))
        {
            throw AccessRefusal.Of(logger, actor, "knowledge source", knowledgeSourceId, DataSourceAdminMessage);
        }

        return actor;
    }

    public static string Name(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            throw new InvalidOperationException(NameRequiredMessage);
        }

        if (trimmed.Length > ProjectKnowledgeSource.MaxNameLength)
        {
            throw new BeaconValidationException(NameTooLongMessage);
        }

        return trimmed;
    }

    /// <summary>The site URL in the one form the host policy allows, without a trailing slash.</summary>
    public static string Site(IKnowledgeSourceHostPolicy hostPolicy, string? baseUrl)
    {
        return hostPolicy.EnsureAllowed(baseUrl).AbsoluteUri.TrimEnd('/');
    }

    /// <summary>
    /// The scope as a source stores it (comma-separated, trimmed, duplicates dropped), after the Confluence client's own
    /// checks of space keys, labels and root page id (<see cref="ConfluenceClient.ScopeCql"/>).
    /// </summary>
    public static KnowledgeSourceStoredScope Scope(IEnumerable<string?>? spaceKeys, IEnumerable<string?>? labels, string? rootPageId)
    {
        var keys = Items(spaceKeys);
        var labelItems = Items(labels);
        if (labelItems.Any(x => x.Contains(',')))
        {
            throw new KnowledgeSourceRefusedException(LabelCommaMessage);
        }

        var root = string.IsNullOrWhiteSpace(rootPageId) ? null : rootPageId.Trim();

        // Throws the client's refusal for any value a sync would refuse; the CQL itself is not kept.
        _ = ConfluenceClient.ScopeCql(new ConfluenceScope(keys, labelItems, root));

        var scope = new KnowledgeSourceStoredScope(
            string.Join(",", keys),
            labelItems.Count == 0 ? null : string.Join(",", labelItems),
            root);
        if (scope.SpaceKeys.Length > ProjectKnowledgeSource.MaxSpaceKeysLength
            || scope.LabelFilter?.Length > ProjectKnowledgeSource.MaxLabelFilterLength
            || scope.RootPageId?.Length > ProjectKnowledgeSource.MaxRootPageIdLength)
        {
            throw new BeaconValidationException(ScopeTooLongMessage);
        }

        return scope;
    }

    /// <summary>The account e-mail and API token, both required and checked as the Confluence client checks them.</summary>
    public static ConfluenceCredentials Credentials(string? email, string? apiToken)
    {
        var trimmedEmail = email?.Trim();
        var token = apiToken?.Trim();
        if (string.IsNullOrEmpty(trimmedEmail)
            || string.IsNullOrEmpty(token)
            || trimmedEmail.Contains(':')
            || trimmedEmail.Any(char.IsControl)
            || token.Any(char.IsControl))
        {
            throw new KnowledgeSourceRefusedException(ConfluenceClient.CredentialsMessage);
        }

        return new ConfluenceCredentials(trimmedEmail, token);
    }

    /// <summary>
    /// New credentials when both values are given, null when neither is (the stored ones stay); refused when only one is,
    /// since the stored e-mail is never read back to pair with a new token.
    /// </summary>
    public static ConfluenceCredentials? ReplacementCredentials(string? email, string? apiToken)
    {
        var hasEmail = !string.IsNullOrWhiteSpace(email);
        var hasToken = !string.IsNullOrWhiteSpace(apiToken);
        if (!hasEmail && !hasToken)
        {
            return null;
        }

        if (hasEmail != hasToken)
        {
            throw new KnowledgeSourceRefusedException(PartialCredentialsMessage);
        }

        return Credentials(email, apiToken);
    }

    /// <summary>Refuses a name another live source of the project carries (<paramref name="exceptId"/>: the source being renamed).</summary>
    public static async Task RequireUniqueNameAsync(
        BeaconContext context,
        int projectId,
        string name,
        int? exceptId,
        CancellationToken cancellationToken)
    {
        var taken = await context.ProjectKnowledgeSources
            .Where(x => x.ProjectId == projectId)
            .Where(x => x.Name == name)
            .Where(x => x.Id != exceptId)
            .AnyAsync(cancellationToken);
        if (taken)
        {
            throw new InvalidOperationException(NameTakenMessage);
        }
    }

    private static List<string> Items(IEnumerable<string?>? values)
    {
        return (values ?? [])
            .Select(x => x?.Trim())
            .Where(x => !string.IsNullOrEmpty(x))
            .Select(x => x!)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }
}
