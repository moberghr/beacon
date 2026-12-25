using Beacon.Core.Configuration;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Enums;
using Beacon.Core.HostDocs;
using Beacon.Core.KnowledgeSources;
using Beacon.Core.Models;

namespace Beacon.Core.Handlers.KnowledgeSources;

/// <summary>
/// What a question-and-answer pair may look like, and how it is stored as one document: the question is the title, the
/// content is the question, an empty line and the answer, so a search for either finds it. A refusal names the rule, never
/// a value.
/// </summary>
internal static class QuestionAnswerInput
{
    internal const int MaxQuestionLength = ProjectKnowledgeSuggestion.MaxQuestionLength;

    internal const string AnswerMessage = "The answer is required, and may not hold a null character.";

    internal static readonly string QuestionMessage = $"The question must be 1 to {MaxQuestionLength} characters on one line.";

    private const string Separator = "\n\n";

    /// <summary>The pair as the document at <paramref name="path"/> of the source, after checking it.</summary>
    public static ImportedDocumentInput Document(
        string path,
        int knowledgeSourceId,
        QuestionAnswerText text)
    {
        return new ImportedDocumentInput(path, text.Question, $"{text.Question}{Separator}{text.Answer}", null)
        {
            KnowledgeSourceId = knowledgeSourceId,
            SourceUrl = text.Link
        };
    }

    public static QuestionAnswerText Text(string? question, string? answer, string? link, KnowledgeSourceQuestionAnswerOptions limits)
    {
        return new QuestionAnswerText(Question(question), Answer(answer, limits), PushSourceInput.Link(link));
    }

    /// <summary>The question, trimmed, after checking it.</summary>
    public static string Question(string? question)
    {
        var trimmedQuestion = question?.Trim();
        if (string.IsNullOrEmpty(trimmedQuestion)
            || trimmedQuestion.Length > MaxQuestionLength
            || !PushSourceInput.IsWellFormed(trimmedQuestion)
            || trimmedQuestion.Any(char.IsControl))
        {
            throw new BeaconValidationException(QuestionMessage);
        }

        return trimmedQuestion;
    }

    /// <summary>The answer, trimmed and with plain line breaks, after checking it.</summary>
    public static string Answer(string? answer, KnowledgeSourceQuestionAnswerOptions limits)
    {
        var trimmedAnswer = answer?.ReplaceLineEndings("\n").Trim();
        if (string.IsNullOrEmpty(trimmedAnswer) || trimmedAnswer.Contains('\0') || !PushSourceInput.IsWellFormed(trimmedAnswer))
        {
            throw new BeaconValidationException(AnswerMessage);
        }

        if (trimmedAnswer.Length > limits.MaxAnswerLength)
        {
            throw new BeaconValidationException($"The answer may be at most {limits.MaxAnswerLength} characters long.");
        }

        return trimmedAnswer;
    }

    /// <summary>The answer in a stored pair's content.</summary>
    public static string AnswerOf(string question, string content)
    {
        var start = question + Separator;

        return content.StartsWith(start, StringComparison.Ordinal) ? content[start.Length..] : content;
    }

    /// <summary>
    /// The limits of a write that adds or changes a pair. Its chunks are bounded like a pushed document's: at most 16 times
    /// the longest pair allowed, whatever the chunk overlap is.
    /// </summary>
    public static ImportedDocumentLimits Limits(KnowledgeSourceOptions options)
    {
        var longestPair = MaxQuestionLength + Separator.Length + options.QuestionAnswers.MaxAnswerLength;

        return new ImportedDocumentLimits(
            options.QuestionAnswers.MaxPairsPerProject,
            long.MaxValue,
            options.Push.MaxChunksPerDocument,
            KnowledgeSourceOptions.MaxChunkOverlapFactor * longestPair);
    }

    /// <summary>One write of the pairs' source: only the pair it names, under the source's row lock.</summary>
    public static ImportedDocumentSet Set(int knowledgeSourceId, IReadOnlyList<ImportedDocumentInput> documents)
    {
        return new ImportedDocumentSet(
            KnowledgeSourceKeys.Of(KnowledgeSourceType.QuestionAnswers, knowledgeSourceId),
            documents,
            ImportedDocumentRemoval.PartialSet);
    }
}

/// <summary>A checked pair: trimmed, with the link only when one is given.</summary>
internal sealed record QuestionAnswerText(string Question, string Answer, string? Link)
{
    // The compiler-generated ToString prints every member; what the curator wrote never reaches a log (§1.11).
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"Question = {RedactedPrint.Of(Question)}, Answer = {RedactedPrint.Of(Answer)}, Link = {RedactedPrint.Of(Link)}");

        return true;
    }
}
