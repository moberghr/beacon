using System.Text.RegularExpressions;
using Beacon.Core.HostData;
using Beacon.Core.Services.Validation;

namespace Beacon.Core.Services.Security;

internal sealed class QueryGuardrailService : IQueryGuardrailService
{
    // Declared first: static fields initialise in textual order and every pattern below is built with it.
    // Each pattern is linear on its own; the timeout is the backstop, and IsMatchFailClosed reads it as a match.
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(250);

    // SQL keywords that indicate write operations
    private static readonly Regex WriteOperationPattern = new(
        @"\b(INSERT\s+INTO|UPDATE\s+\w|DELETE\s+FROM|DROP\s+|ALTER\s+|TRUNCATE\s+|CREATE\s+|GRANT\s+|REVOKE\s+|EXEC\s+|EXECUTE\s+|MERGE\s+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        MatchTimeout);

    // Common PII column name patterns, banking identifiers included (IBAN, account number, OIB, JMBG). The short banking
    // words match as a whole name segment only — snake_case, camelCase or an upper-case run (customer_iban, ClientOib,
    // IBANNumber) — never inside a longer word (Libanon, Kibana, foible); the boundaries are case-sensitive. A contact
    // word that names another table's row (address, phone, mobile, gsm, zip code, postal code) does not match when an id
    // suffix ends the name right after it (address_id, zip_code_id, PhoneId, address_ids): that column holds a key, not
    // the value. Every other word, email among them (an email_id is often the address itself), matches whatever follows.
    private static readonly Regex PiiColumnPattern = new(
        @"(email|e_mail|(?>telephone|phone|mobile|(?-i:(?<![A-Za-z])|(?<=[a-z])(?=[A-Z]))gsm|ip_address|address|zip_?code|postal(?:_?code)?)(?!_?ids?(?![a-z0-9_]))|ssn|social_security|tax_id|passport|credit_card|card_number|cvv|password|pwd|secret|token|birth_?date|dob|national_id|(?-i:(?<![A-Za-z])|(?<=[a-z])(?=[A-Z]))(iban|oib|jmbg)s?(?-i:(?![A-Za-z])|(?<=[a-z])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z]))|(account|acct)_?(no|nr|num|number)(?![a-z]))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        MatchTimeout);

    // Stacked statement whose second statement writes.
    private static readonly Regex DangerousPattern = new(
        @";\s*(INSERT|UPDATE|DELETE|DROP|ALTER|TRUNCATE|CREATE|EXEC)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        MatchTimeout);

    // A `/*` followed — anywhere later — by a write keyword and then by a `*/`. Same language as the former
    // `/\*.*?(INSERT|UPDATE|DELETE|DROP).*?\*/` alternative, which backtracked super-linearly (16 KB → 1.7 s):
    // anchored at \A, each atomic lazy step commits to the EARLIEST occurrence, which is the one most likely to
    // complete the match (the keywords cannot overlap one another), so the scan is one linear pass. Kept rather
    // than dropped because it is not redundant: it rejects write keywords WriteOperationPattern cannot see, such
    // as a MySQL executable comment `/*!50000DELETE*/ FROM t`.
    private static readonly Regex CommentHiddenWritePattern = new(
        @"\A(?>.*?/\*)(?>.*?(?:INSERT|UPDATE|DELETE|DROP))(?>.*?\*/)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.Singleline,
        MatchTimeout);

    // Matches when the query does NOT start with SELECT, WITH or EXPLAIN — phrased as a rejection so it goes
    // through IsMatchFailClosed like every other check (a timeout rejects rather than admits).
    private static readonly Regex NonReadOnlyPrefixPattern = new(
        @"^(?!\s*(SELECT|WITH|EXPLAIN)\s)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        MatchTimeout);

    public QueryValidationResult ValidateQuery(string sql, QueryGuardrailOptions? options = null)
    {
        options ??= new QueryGuardrailOptions();

        if (string.IsNullOrWhiteSpace(sql))
            return new QueryValidationResult(false, "Query cannot be empty");

        var trimmedSql = sql.Trim();

        if (options.ReadOnly)
        {
            // Judged without its comments when the dialect is known, so a leading "-- note" or a "/* delete old rows */"
            // remark does not read as a write; executable comments and hints stay and are judged like any other text.
            var statement = SqlCommentStripper.Strip(trimmedSql, options.Dialect).Trim();

            // The write and stacked-statement patterns judge the statement with the text inside its string literals blanked,
            // so a value such as 'please delete; drop this' does not read as a statement; the comments that stayed (executable
            // comments, hints) and quoted names are kept. SQL the dialect's tokenizer cannot read so is judged as written.
            var code = SqlCommentStripper.TryMaskStringLiterals(statement, options.Dialect, out var masked) ? masked : statement;

            // Check for write operations
            if (IsMatchFailClosed(WriteOperationPattern, code))
            {
                return new QueryValidationResult(false, "Write operations are not allowed. Only SELECT queries are permitted.", false);
            }

            // Check for dangerous patterns (stacked queries with writes, comments hiding writes). The comment pattern keeps
            // judging the statement as the comment stripper left it, literals included.
            if (IsMatchFailClosed(DangerousPattern, code) || IsMatchFailClosed(CommentHiddenWritePattern, statement))
            {
                return new QueryValidationResult(false, "Query contains potentially dangerous patterns.", false);
            }

            // Must start with SELECT, WITH, or EXPLAIN
            if (IsMatchFailClosed(NonReadOnlyPrefixPattern, statement))
            {
                return new QueryValidationResult(false, "Query must start with SELECT, WITH, or EXPLAIN.", false);
            }
        }

        // Detect PII columns in the query. Not a yes/no check, so it cannot go through IsMatchFailClosed: a
        // timeout here propagates and aborts the call, which runs nothing.
        List<string>? piiColumns = null;
        if (options.DetectPii)
        {
            var matches = PiiColumnPattern.Matches(trimmedSql);
            if (matches.Count > 0)
                piiColumns = matches.Select(m => m.Value).Distinct().ToList();

            // Also match against custom PII patterns. One that cannot be evaluated (invalid, or not finished within its
            // timeout) refuses the query (fail closed, as IsPiiColumn): what it would have found cannot be masked. The
            // refusal names the pattern by its position, never its text or the SQL.
            if (options.CustomPiiPatterns is { Count: > 0 })
            {
                piiColumns ??= [];
                for (var position = 0; position < options.CustomPiiPatterns.Count; position++)
                {
                    try
                    {
                        foreach (Match match in CustomPiiPattern.Get(options.CustomPiiPatterns[position]).Matches(trimmedSql))
                        {
                            if (!piiColumns.Contains(match.Value, StringComparer.OrdinalIgnoreCase))
                            {
                                piiColumns.Add(match.Value);
                            }
                        }
                    }
                    catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
                    {
                        return new QueryValidationResult(false, CustomPatternNotEvaluatedMessage(position + 1));
                    }
                }
            }
        }

        return new QueryValidationResult(true, PiiColumns: piiColumns);
    }

    /// <summary>The refusal of a query a custom PII pattern could not be evaluated over; <paramref name="position"/> counts from 1.</summary>
    internal static string CustomPatternNotEvaluatedMessage(int position) =>
        $"Custom PII pattern {position} could not be evaluated over the query, so the query was refused. Check the pattern in the MCP settings.";

    public bool IsPiiColumn(string columnName, IReadOnlyList<string>? customPatterns = null)
    {
        if (IsMatchFailClosed(PiiColumnPattern, columnName))
        {
            return true;
        }

        if (customPatterns is not { Count: > 0 })
        {
            return false;
        }

        foreach (var pattern in customPatterns)
        {
            try
            {
                if (CustomPiiPattern.Get(pattern).IsMatch(columnName))
                {
                    return true;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
            {
                // Fail CLOSED: if a custom pattern can't be evaluated, treat the column as PII rather
                // than risk leaking it. New patterns are checked at write time, so this is defensive.
                return true;
            }
        }

        return false;
    }

    public Dictionary<string, object?> MaskPiiValues(Dictionary<string, object?> row, IEnumerable<string> piiColumns)
    {
        var piiSet = new HashSet<string>(piiColumns, StringComparer.OrdinalIgnoreCase);
        var masked = new Dictionary<string, object?>(row);

        foreach (var key in masked.Keys.ToList())
        {
            if (piiSet.Contains(key) && masked[key] != null)
            {
                // A value already masked in full (a host data source's masked column, as the provider returns it) stays
                // exactly as it is: masking it again would only lengthen it.
                var value = masked[key]?.ToString() ?? "";
                masked[key] = value.Length <= 2 || value == HostResultMasker.MaskedValue ? HostResultMasker.MaskedValue : $"{value[..1]}***{value[^1..]}";
            }
        }

        return masked;
    }

    // The one seam every guardrail match goes through (§1.5 fail closed): a pattern that cannot finish within its
    // timeout counts as a match — the dangerous / PII answer — never as a pass. Internal for unit tests.
    internal static bool IsMatchFailClosed(Regex pattern, string input)
    {
        try
        {
            return pattern.IsMatch(input);
        }
        catch (RegexMatchTimeoutException)
        {
            return true;
        }
    }
}
