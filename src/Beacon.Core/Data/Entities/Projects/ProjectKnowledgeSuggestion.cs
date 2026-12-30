using Beacon.Core.Data.Entities.Base;
using Beacon.Core.Data.Enums;

namespace Beacon.Core.Data.Entities.Projects;

/// <summary>
/// A reported knowledge gap or a suggested question-and-answer pair waiting for a curator. Its text is untrusted and may
/// hold personal data: only the project's curators read it, and nothing serves it, searches it or puts it in a prompt. The
/// row is deleted when a curator accepts or dismisses it, so it exists only while it waits; the retention job deletes it too.
/// </summary>
public class ProjectKnowledgeSuggestion : BaseEntity
{
    /// <summary>The longest question, as for a question-and-answer pair.</summary>
    public const int MaxQuestionLength = 500;

    public int ProjectId { get; set; }

    public KnowledgeSuggestionKind Kind { get; set; }

    /// <summary>The question, on one line; empty once the content expiry or the content lock cleared it, and then never listed.</summary>
    public required string Question { get; set; }

    /// <summary>The proposed answer (Markdown); null on a gap no curator has drafted an answer for.</summary>
    public string? Answer { get; set; }

    /// <summary>Where the answer comes from (https), or null.</summary>
    public string? Link { get; set; }

    /// <summary>How many reports this row stands for: 1, and for a gap one more for every similar question reported since.</summary>
    public int ReportCount { get; set; } = 1;

    public DateTime LastReportedTime { get; set; }

    public Project Project { get; set; } = null!;
}
