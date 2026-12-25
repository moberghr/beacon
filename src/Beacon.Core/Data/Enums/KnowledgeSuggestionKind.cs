namespace Beacon.Core.Data.Enums;

/// <summary>
/// What waits for a curator in a project's review list.
/// </summary>
public enum KnowledgeSuggestionKind
{
    /// <summary>
    /// A question the project's knowledge did not answer; similar ones are one row with a count
    /// </summary>
    Gap = 1,

    /// <summary>
    /// A question with an answer someone proposes as a question-and-answer pair
    /// </summary>
    Pair = 2
}
