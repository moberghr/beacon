namespace Beacon.Core.Models;

/// <summary>Upper bounds on user-supplied input the backend accepts.</summary>
public static class InputLimits
{
    /// <summary>Longest corrected SQL a feedback verdict may carry, in characters.</summary>
    public const int FeedbackCorrectedSqlMaxLength = 100_000;

    /// <summary>Longest note a feedback verdict may carry, in characters.</summary>
    public const int FeedbackNoteMaxLength = 2_000;

    /// <summary>Longest golden case question, in characters.</summary>
    public const int GoldenQuestionMaxLength = 4_000;

    /// <summary>Longest golden case gold SQL, in characters.</summary>
    public const int GoldenSqlMaxLength = 100_000;

    /// <summary>Longest golden case note, in characters.</summary>
    public const int GoldenNotesMaxLength = 2_000;

    /// <summary>Most items a list request returns when it names a size (a <c>take</c> or history limit).</summary>
    public const int MaxListTake = 200;

    /// <summary>Longest project name, in characters: the length of its column.</summary>
    public const int ProjectNameMaxLength = 200;

    /// <summary>Longest project description, in characters: the length of its column.</summary>
    public const int ProjectDescriptionMaxLength = 2_000;

    /// <summary>Longest repository URL of a project, in characters: the length of its column.</summary>
    public const int RepositoryUrlMaxLength = 500;

    /// <summary>Longest API key name, in characters: the length of its column.</summary>
    public const int ApiKeyNameMaxLength = 200;

    /// <summary>Longest comment a reviewer gives a change request's decision, in characters: the length of its column.</summary>
    public const int ReviewCommentMaxLength = 2_000;
}
