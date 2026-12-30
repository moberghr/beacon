using System.Globalization;
using System.Text;

namespace Beacon.Core.KnowledgeSources.Suggestions;

/// <summary>
/// Tells whether two reported questions ask about the same thing, from their words alone: case, accents, punctuation,
/// word order, a plural "s" and common English question words do not count, and the words left must overlap by at least
/// <see cref="Threshold"/> (shared words over all words). Words with a digit must be the same on both sides, so "form 12"
/// and "form 13" stay apart. No model and no outbound call; the text never leaves the process.
/// </summary>
internal static class KnowledgeGapSimilarity
{
    internal const double Threshold = 0.6;

    private const int ShortestPlural = 4;

    // Words that say how a question is asked, not what it is about. "not" and "without" are left out on purpose.
    private static readonly HashSet<string> QuestionWords = new(StringComparer.Ordinal)
    {
        "a", "an", "and", "any", "are", "as", "at", "be", "by", "can", "could", "did", "do", "does", "for", "from", "get",
        "had", "has", "have", "how", "i", "if", "in", "is", "it", "its", "me", "my", "of", "on", "or", "our", "please",
        "should", "so", "that", "the", "their", "them", "there", "these", "they", "this", "to", "us", "was", "we", "were",
        "what", "when", "where", "which", "who", "why", "will", "with", "would", "you", "your"
    };

    /// <summary>The words <paramref name="question"/> is compared by.</summary>
    public static IReadOnlySet<string> WordsOf(string question)
    {
        var words = Split(question);
        var telling = words
            .Where(x => !QuestionWords.Contains(x))
            .Select(Singular)
            .ToHashSet(StringComparer.Ordinal);

        // A question made of nothing else is compared by all its words.
        return telling.Count > 0 ? telling : words.ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// The id of the candidate most like <paramref name="question"/>, the oldest of equals; null when none is similar enough.
    /// </summary>
    public static int? MostSimilar(string question, IEnumerable<(int Id, string Question)> candidates)
    {
        var words = WordsOf(question);
        int? best = null;
        var bestScore = 0d;
        foreach (var candidate in candidates.OrderBy(x => x.Id))
        {
            var score = string.Equals(question, candidate.Question, StringComparison.OrdinalIgnoreCase)
                ? 1
                : Score(words, WordsOf(candidate.Question));
            if (score >= Threshold && score > bestScore)
            {
                best = candidate.Id;
                bestScore = score;
            }
        }

        return best;
    }

    private static double Score(IReadOnlySet<string> first, IReadOnlySet<string> second)
    {
        // Questions without a letter or digit are the same only when they are equal, which the caller has checked.
        if (first.Count == 0 || second.Count == 0)
        {
            return 0;
        }

        if (!first.Where(HasDigit).ToHashSet(StringComparer.Ordinal).SetEquals(second.Where(HasDigit)))
        {
            return 0;
        }

        var shared = first.Count(second.Contains);

        return (double)shared / (first.Count + second.Count - shared);
    }

    // Runs of letters and digits, lower-case and without accents.
    private static List<string> Split(string text)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        foreach (var rune in text.Normalize(NormalizationForm.FormKD).EnumerateRunes())
        {
            // An accent belongs to the letter before it, and an apostrophe joins ("what's" is one word).
            if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.NonSpacingMark || rune.Value is '\'' or 0x2019)
            {
                continue;
            }

            if (Rune.IsLetterOrDigit(rune))
            {
                word.Append(Rune.ToLowerInvariant(rune).ToString());
                continue;
            }

            Take(words, word);
        }

        Take(words, word);

        return words;
    }

    private static void Take(List<string> words, StringBuilder word)
    {
        if (word.Length > 0)
        {
            words.Add(word.ToString());
            word.Clear();
        }
    }

    private static string Singular(string word)
    {
        return word.Length >= ShortestPlural && word.EndsWith('s') && !word.EndsWith("ss", StringComparison.Ordinal) && !HasDigit(word)
            ? word[..^1]
            : word;
    }

    private static bool HasDigit(string word)
    {
        return word.Any(char.IsDigit);
    }
}
