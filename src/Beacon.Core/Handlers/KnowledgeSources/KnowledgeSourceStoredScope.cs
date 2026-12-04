using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.KnowledgeSources;

namespace Beacon.Core.Handlers.KnowledgeSources;

/// <summary>A knowledge source's scope in its stored form: comma-separated space keys and labels, an optional root page id.</summary>
internal sealed record KnowledgeSourceStoredScope(string SpaceKeys, string? LabelFilter, string? RootPageId)
{
    public int SpaceKeyCount => ConfluenceScope.FromStored(SpaceKeys, LabelFilter, RootPageId).SpaceKeys.Count;

    public int LabelCount => ConfluenceScope.FromStored(SpaceKeys, LabelFilter, RootPageId).Labels.Count;

    /// <summary>Whether <paramref name="source"/> stores the same scope: the same space keys and labels in any order, and the same root page.</summary>
    public bool Matches(ProjectKnowledgeSource source)
    {
        var stored = ConfluenceScope.FromStored(source.SpaceKeys, source.LabelFilter, source.RootPageId);
        var wanted = ConfluenceScope.FromStored(SpaceKeys, LabelFilter, RootPageId);

        return stored.SpaceKeys.ToHashSet(StringComparer.Ordinal).SetEquals(wanted.SpaceKeys)
            && stored.Labels.ToHashSet(StringComparer.Ordinal).SetEquals(wanted.Labels)
            && stored.RootPageId == wanted.RootPageId;
    }
}
