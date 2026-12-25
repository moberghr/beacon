using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.KnowledgeSources;

namespace Beacon.Core.HostDocs;

/// <summary>One <c>ExposeDocs</c> call, validated and captured at registration time. Held as a singleton.</summary>
internal sealed class HostDocsRegistration
{
    public HostDocsRegistration(HostDocsOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.ProjectName))
        {
            throw new InvalidOperationException("ExposeDocs requires ProjectName (the project the documents attach to).");
        }

        if (options.Sources.Count == 0)
        {
            throw new InvalidOperationException("ExposeDocs requires at least one FromDirectory or FromEmbeddedResources source.");
        }

        if (options.MaxDocumentBytes <= 0)
        {
            throw new InvalidOperationException("ExposeDocs: MaxDocumentBytes must be positive.");
        }

        if (!Enum.IsDefined(options.Audience))
        {
            throw new InvalidOperationException("ExposeDocs: Audience must be Project, SignedIn or Public.");
        }

        var tooLong = options.Sources
            .Where(x => x.Key.Length > ProjectImportedDocument.MaxSourceKeyLength)
            .Select(x => x.Key)
            .FirstOrDefault();

        if (tooLong != null)
        {
            throw new InvalidOperationException($"ExposeDocs: source key '{tooLong}' is longer than {ProjectImportedDocument.MaxSourceKeyLength} characters; use a shorter path or prefix.");
        }

        // A knowledge source's documents are written under its own source keys; a host source under one of them would
        // replace and archive them, and they would be taken for the host's.
        var reserved = options.Sources
            .Where(x => KnowledgeSourceKeys.ReservedPrefixOf(x.Key) != null)
            .Select(x => x.Key)
            .FirstOrDefault();

        if (reserved != null)
        {
            throw new InvalidOperationException($"ExposeDocs: source key '{reserved}' starts with '{KnowledgeSourceKeys.ReservedPrefixOf(reserved)}', which is reserved for knowledge sources.");
        }

        var duplicate = options.Sources
            .GroupBy(x => x.Key, StringComparer.Ordinal)
            .Where(x => x.Count() > 1)
            .Select(x => x.Key)
            .FirstOrDefault();

        if (duplicate != null)
        {
            throw new InvalidOperationException($"ExposeDocs: source '{duplicate}' is declared twice.");
        }

        Options = options;
        ProjectName = options.ProjectName.Trim();
    }

    public HostDocsOptions Options { get; }

    public string ProjectName { get; }

    public IReadOnlyList<HostDocsSource> Sources => Options.Sources;
}
