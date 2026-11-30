using System.Text.RegularExpressions;

namespace Beacon.Core.Services;

/// <summary>
/// Pulls the SQL out of a model response: the body of the first code fence, or from the first SELECT, WITH or EXPLAIN
/// when there is no fence, cut after the last semicolon.
/// </summary>
internal static class SqlResponseCleaner
{
    // A whole keyword followed by any whitespace: models often put SELECT or WITH alone on its line, and a search for the
    // keyword and a space would then miss it, or find a subquery's SELECT instead. Linear-time engine, so no timeout.
    private static readonly Regex Keyword = new(
        @"\b(?:SELECT|WITH|EXPLAIN)\s",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    /// <param name="content">The model's response.</param>
    /// <param name="foundSql">False when the response has neither a code fence nor a SELECT, WITH or EXPLAIN keyword, so what comes back is only the trimmed text.</param>
    public static string Clean(string content, out bool foundSql)
    {
        var sql = content.Trim();
        foundSql = true;

        if (sql.Contains("```"))
        {
            var startIdx = sql.IndexOf("```", StringComparison.Ordinal);
            var afterFence = sql[(startIdx + 3)..];
            var newlineIdx = afterFence.IndexOf('\n');
            if (newlineIdx >= 0)
            {
                afterFence = afterFence[(newlineIdx + 1)..];
            }

            var endIdx = afterFence.IndexOf("```", StringComparison.Ordinal);
            sql = endIdx >= 0 ? afterFence[..endIdx].Trim() : afterFence.Trim();
        }
        else
        {
            var keyword = Keyword.Match(sql);
            foundSql = keyword.Success;
            if (keyword.Index > 0)
            {
                sql = sql[keyword.Index..].Trim();
            }
        }

        var lastSemicolon = sql.LastIndexOf(';');
        if (lastSemicolon >= 0)
        {
            sql = sql[..(lastSemicolon + 1)].Trim();
        }

        return sql;
    }
}
