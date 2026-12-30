using System.Globalization;
using Beacon.Core.Data.Enums;

namespace Beacon.Core.KnowledgeSources;

/// <summary>
/// The source keys knowledge sources store their documents under: the type's prefix and the source's id
/// (<c>confluence:12</c>, <c>push:13</c>, <c>qa:14</c>, <c>upload:15</c>, <c>website:16</c>). The prefixes are reserved: a host documentation source may not use one
/// (<see cref="HostDocs.HostDocsRegistration"/>, compared ignoring case), so host documents, and the documents of two
/// sources, never share a key.
/// </summary>
internal static class KnowledgeSourceKeys
{
    internal const string ConfluencePrefix = "confluence:";

    internal const string PushPrefix = "push:";

    internal const string QuestionAnswersPrefix = "qa:";

    internal const string UploadPrefix = "upload:";

    internal const string WebsitePrefix = "website:";

    private static readonly string[] Prefixes = [ConfluencePrefix, PushPrefix, QuestionAnswersPrefix, UploadPrefix, WebsitePrefix];

    public static string Of(KnowledgeSourceType type, int knowledgeSourceId)
    {
        var prefix = type switch
        {
            KnowledgeSourceType.Confluence => ConfluencePrefix,
            KnowledgeSourceType.Push => PushPrefix,
            KnowledgeSourceType.QuestionAnswers => QuestionAnswersPrefix,
            KnowledgeSourceType.Upload => UploadPrefix,
            KnowledgeSourceType.Website => WebsitePrefix,
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "This knowledge source type has no source key.")
        };

        return string.Create(CultureInfo.InvariantCulture, $"{prefix}{knowledgeSourceId}");
    }

    /// <summary>The reserved prefix <paramref name="sourceKey"/> starts with, ignoring case; null for any other key.</summary>
    public static string? ReservedPrefixOf(string sourceKey)
    {
        return Prefixes
            .Where(x => sourceKey.StartsWith(x, StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();
    }

    /// <summary>
    /// The knowledge source a source key belongs to, or null for a key without a reserved prefix. A reserved key that names
    /// no source id is refused, never read as a host key.
    /// </summary>
    public static int? KnowledgeSourceIdOf(string sourceKey)
    {
        var prefix = ReservedPrefixOf(sourceKey);
        if (prefix == null)
        {
            return null;
        }

        if (int.TryParse(sourceKey.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
        {
            return id;
        }

        throw new ArgumentException("A source key reserved for knowledge sources names no knowledge source.", nameof(sourceKey));
    }
}
