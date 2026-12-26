namespace Beacon.Core.Data.Enums;

/// <summary>
/// What a project knowledge source's documents come from.
/// </summary>
public enum KnowledgeSourceType
{
    /// <summary>
    /// A Confluence Cloud site
    /// </summary>
    Confluence = 1,

    /// <summary>
    /// Documents an external system writes through the push API with an API key the source names
    /// </summary>
    Push = 2,

    /// <summary>
    /// Question-and-answer pairs the project's curators write in the app: one live source per project
    /// </summary>
    QuestionAnswers = 3,

    /// <summary>
    /// Markdown and Word files a DataSourceAdmin uploads in the app
    /// </summary>
    Upload = 4,

    /// <summary>
    /// The public pages of a website, found by its sitemap or by following links from a start address
    /// </summary>
    Website = 5
}
