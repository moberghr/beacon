using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Beacon.Core.Authorization;
using Beacon.Core.Configuration;
using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.HostDocs;
using Beacon.Core.Models;
using Beacon.Core.Services.Security;

namespace Beacon.Core.Handlers.KnowledgeSources;

/// <summary>
/// What a push source and a pushed document may look like. A refusal names the rule, never a value.
/// </summary>
internal static partial class PushSourceInput
{
    internal const int MaxApiKeys = 20;

    internal const int MaxTitleLength = 500;

    private const string EncodedSlash = "%2F";

    internal const string KeyMessage =
        "The key must be 1 to 100 characters: lower-case letters, digits, dots, hyphens and underscores, starting with a letter or digit.";

    internal const string KeyTakenMessage = "Another push source of this project already has this key.";

    internal const string ApiKeysMessage =
        "Every API key must be active, hold the Execute scope, be limited to this project only and have the Project audience.";

    internal const string ContentMessage = "The content is required, and may not hold a null character.";

    internal const string ApiKeysMissingMessage = "The list of API keys is required: send the whole list, or an empty one to let no key write.";

    internal static readonly string TooManyApiKeysMessage = $"A push source may name at most {MaxApiKeys} API keys.";

    internal static readonly string PathMessage =
        $"The path must be 1 to {ProjectImportedDocument.MaxPathLength} characters in segments separated by single slashes: an encoded slash (%2F) counts as a slash; no . or .. segment, no space at a segment's start or end, no backslash and no control character.";

    internal static readonly string TitleMessage = $"The title must be 1 to {MaxTitleLength} characters, without control characters.";

    internal static readonly string LinkMessage =
        $"The link must be an absolute https URL of at most {ProjectImportedDocument.MaxSourceUrlLength} characters, with spaces and special characters escaped.";

    public static string Key(string? key)
    {
        if (key == null || !KeyPattern().IsMatch(key))
        {
            throw new BeaconValidationException(KeyMessage);
        }

        return key;
    }

    /// <summary>The API key ids, each once.</summary>
    public static List<int> ApiKeyIds(IReadOnlyCollection<int>? apiKeyIds)
    {
        var ids = (apiKeyIds ?? [])
            .Distinct()
            .Order()
            .ToList();
        if (ids.Count > MaxApiKeys)
        {
            throw new BeaconValidationException(TooManyApiKeysMessage);
        }

        return ids;
    }

    /// <summary>
    /// Refuses a key that could not write here anyway: one that is missing, revoked or expired, without the Execute scope,
    /// not limited to exactly this project, or served documents only (its highest audience is narrower than the project, so the
    /// API refuses its writes). One answer for all of them, so it tells nothing about a key.
    /// </summary>
    public static async Task RequireUsableKeysAsync(
        BeaconContext context,
        int projectId,
        IReadOnlyCollection<int> apiKeyIds,
        DateTime now,
        CancellationToken cancellationToken)
    {
        if (apiKeyIds.Count == 0)
        {
            return;
        }

        var keys = await context.ApiKeyCredentials
            .Where(x => apiKeyIds.Contains(x.Id))
            .Where(x => !x.IsRevoked)
            .Where(x => x.ExpiresAt == null || x.ExpiresAt > now)
            .Where(x => x.MaxDocumentAudience == DocumentAudience.Project)
            .Select(x =>
                new
                {
                    x.Scopes,
                    x.AllowedProjectIds
                })
            .ToListAsync(cancellationToken);
        var usable = keys
            .Where(x => ApiKeyGrants.ReadScopes(x.Scopes)?.Contains(BeaconScopes.Execute) == true)
            .Where(x => IsLimitedTo(ApiKeyGrants.ReadProjectIds(x.AllowedProjectIds), projectId))
            .Count();
        if (usable != apiKeyIds.Count)
        {
            throw new BeaconValidationException(ApiKeysMessage);
        }
    }

    /// <summary>Whether a key's project list names this project and no other.</summary>
    public static bool IsLimitedTo(IReadOnlyList<int>? projectIds, int projectId)
    {
        return projectIds is { Count: > 0 } && projectIds.All(x => x == projectId);
    }

    /// <summary>
    /// A document's path as it is stored. An encoded slash reaches the route undecoded (a client generated from the OpenAPI
    /// document sends the whole path as one parameter), so it is read as a slash first and every other rule judges the
    /// result: a path never holds the text of an encoded slash.
    /// </summary>
    public static string Path(string? path)
    {
        var decoded = path?.Replace(EncodedSlash, "/", StringComparison.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(decoded)
            || decoded.Length > ProjectImportedDocument.MaxPathLength
            || decoded.Contains('\\')
            || !IsWellFormed(decoded)
            || decoded.Any(char.IsControl)
            || decoded.Split('/').Any(x => x.Length == 0 || x == "." || x == ".." || x.Trim() != x))
        {
            throw new BeaconValidationException(PathMessage);
        }

        return decoded;
    }

    public static string Title(string? title)
    {
        var trimmed = title?.Trim();
        if (string.IsNullOrEmpty(trimmed)
            || trimmed.Length > MaxTitleLength
            || !IsWellFormed(trimmed)
            || trimmed.Any(char.IsControl))
        {
            throw new BeaconValidationException(TitleMessage);
        }

        return trimmed;
    }

    public static string Content(string? content, KnowledgeSourcePushOptions limits)
    {
        if (string.IsNullOrWhiteSpace(content) || content.Contains('\0') || !IsWellFormed(content))
        {
            throw new BeaconValidationException(ContentMessage);
        }

        if (Encoding.UTF8.GetByteCount(content) > limits.MaxDocumentBytes)
        {
            throw new BeaconValidationException($"The content may be at most {limits.MaxDocumentBytes} bytes.");
        }

        return content;
    }

    /// <summary>The link, or null when none is given; only one a reader is shown (<see cref="ImportedDocumentSource.LinkOf"/>).</summary>
    public static string? Link(string? link)
    {
        var trimmed = link?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        if (trimmed.Length > ProjectImportedDocument.MaxSourceUrlLength || ImportedDocumentSource.LinkOf(trimmed) == null)
        {
            throw new BeaconValidationException(LinkMessage);
        }

        return trimmed;
    }

    // A lone surrogate cannot be stored as UTF-8.
    internal static bool IsWellFormed(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsSurrogate(text[i]))
            {
                continue;
            }

            if (!char.IsHighSurrogate(text[i]) || i + 1 == text.Length || !char.IsLowSurrogate(text[i + 1]))
            {
                return false;
            }

            i++;
        }

        return true;
    }

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9._-]{0,99}\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex KeyPattern();
}
