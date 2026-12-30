namespace Beacon.Core.Helpers;

/// <summary>Markdown code for text Beacon did not write.</summary>
internal static class MarkdownCode
{
    /// <summary>
    /// <paramref name="line"/> (one line, already made safe for its reader) as a code span: fenced by more backticks than the
    /// longest run inside it, and padded with a space when it starts or ends with one, so no backtick in it closes the span.
    /// </summary>
    public static string Span(string line)
    {
        var longestRun = 0;
        var run = 0;
        foreach (var character in line)
        {
            run = character == '`' ? run + 1 : 0;
            longestRun = Math.Max(longestRun, run);
        }

        var fence = new string('`', longestRun + 1);
        var padding = line.StartsWith('`') || line.EndsWith('`') ? " " : string.Empty;

        return fence + padding + line + padding + fence;
    }
}
