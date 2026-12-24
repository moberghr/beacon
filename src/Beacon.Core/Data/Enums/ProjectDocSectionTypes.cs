namespace Beacon.Core.Data.Enums;

/// <summary>What the stored text of a documentation section can hold.</summary>
public static class ProjectDocSectionTypes
{
    /// <summary>
    /// The sections whose stored text holds no values read from the data: documentation generation hands them none. This list
    /// is the one place a type is declared safe; every other type, one this version does not know included, counts as
    /// listing values (<see cref="ListsValues"/>).
    /// </summary>
    public static IReadOnlyList<ProjectDocSectionType> NotListingValues { get; } =
    [
        ProjectDocSectionType.ProjectOverview,
        ProjectDocSectionType.DataFlows,
        ProjectDocSectionType.CodeLineage,
        ProjectDocSectionType.DataQuality,
        ProjectDocSectionType.ApiDocumentation
    ];

    /// <summary>
    /// The sections documentation generation hands discovered column values to — business domains, data model and
    /// glossary — whose stored text can therefore list values read from the data. A prompt that sends their stored text
    /// carries row data to the LLM provider, and none is sent while row data may not reach it
    /// (<c>Beacon:Mcp:ForbidRowDataToLlm</c>). A type this version does not know cannot be on the list: judge a stored
    /// section with <see cref="ListsValues"/>, or by its absence from <see cref="NotListingValues"/> in SQL.
    /// </summary>
    public static IReadOnlyList<ProjectDocSectionType> ListingValues { get; } = Enum.GetValues<ProjectDocSectionType>()
        .Where(x => x.ListsValues())
        .ToList();

    /// <summary>
    /// True when the stored text of a <paramref name="sectionType"/> section can list discovered values; also for a type this
    /// version does not know, such as one a newer version stored.
    /// </summary>
    public static bool ListsValues(this ProjectDocSectionType sectionType)
    {
        return !NotListingValues.Contains(sectionType);
    }
}
