using System.Diagnostics.CodeAnalysis;
using SqlParser;
using SqlParser.Dialects;
using SqlParser.Tokens;

namespace Beacon.Core.Services.Validation;

/// <summary>
/// Removes the comments from SQL before the regex guardrail judges it, so a saved query that starts with
/// <c>-- Revenue by month</c> or explains itself with <c>/* delete old rows first */</c> is judged by its statement, not
/// by its prose. Comments are found by the dialect's tokenizer — the one the AST stage parses with — and each is replaced
/// by a space; MySQL executable comments and optimizer hints (<c>/*!…*/</c>, <c>/*+…*/</c>) are code, so they stay.
/// Fail closed: the text comes back unchanged (and is judged with its comments) when the dialect is unknown, the SQL does
/// not tokenize, the SQL holds a control character or a Unicode noncharacter (the tokenizer reads U+FFFF as the end of its
/// input, so its tokens would not cover the text), the SQL relies on a lexical rule the engine reads differently from the
/// parser (the AST stage refuses it), a block comment holds another <c>/*</c> on an engine that does not nest them, or a
/// comment's own text — its marker and value, measured from where it starts — does not match the SQL, does not end where
/// the engine ends it, or is not followed directly by the next token or the end of the input.
/// The AST stage is not affected: it always parses the SQL as written.
/// </summary>
internal static class SqlCommentStripper
{
    /// <summary>The SQL with its line and block comments replaced by a space.</summary>
    public static string Strip(string sql, string? dialect)
    {
        return Strip(sql, dialect, lineCommentsOnly: false);
    }

    /// <summary>
    /// The SQL with its line comments (<c>--</c>, and <c>#</c> / <c>//</c> where the dialect has them) replaced by a space,
    /// so the text can be put on one line without a comment swallowing the rest of the statement.
    /// </summary>
    public static string StripLineComments(string sql, string? dialect)
    {
        return Strip(sql, dialect, lineCommentsOnly: true);
    }

    /// <summary>
    /// True when every comment marker in <paramref name="sql"/> (<c>/*</c>, and the line-comment markers the dialect reads)
    /// lies inside a string literal as the dialect's tokenizer reads it, and the SQL holds no comment at all — so the markers
    /// are text the statement compares or returns, not comments. Fails closed (false) under the same conditions as
    /// <see cref="Strip(string, string?)"/>: an unknown dialect, SQL that does not tokenize, a disallowed character, a lexical
    /// rule the engine reads differently from the parser — and also SQL holding a surrogate pair, a literal whose text does
    /// not start and end with its quotes, or tokens that do not cover the text one after another.
    /// </summary>
    public static bool MarkersOnlyInLiterals(string sql, string? dialect)
    {
        if (string.IsNullOrEmpty(sql) || SqlAst.IndexOfDisallowedCharacter(sql) >= 0 || sql.Any(char.IsSurrogate))
        {
            return false;
        }

        var parserDialect = SqlDialects.Resolve(dialect);
        if (parserDialect is GenericDialect || SqlReadOnlyAstValidator.RejectLexicalDifferences(sql, dialect, parserDialect) != null)
        {
            return false;
        }

        IList<Token> tokens;
        try
        {
            tokens = new Tokenizer().Tokenize(sql, parserDialect);
        }
        catch (Exception)
        {
            return false;
        }

        var lineStarts = LineStarts(sql);
        var literals = new List<(int Start, int End)>();
        var previous = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i] is Whitespace { WhitespaceKind: WhitespaceKind.InlineComment or WhitespaceKind.MultilineComment })
            {
                return false;
            }

            var start = OffsetOf(tokens[i].Location, lineStarts, sql.Length);
            var end = i + 1 < tokens.Count ? OffsetOf(tokens[i + 1].Location, lineStarts, sql.Length) : sql.Length;
            if (start != previous || end <= start)
            {
                return false;
            }

            previous = end;
            if (!IsStringLiteral(tokens[i]))
            {
                continue;
            }

            if (!IsQuotedSpan(sql, start, end))
            {
                return false;
            }

            literals.Add((start, end));
        }

        if (previous != sql.Length)
        {
            return false;
        }

        foreach (var (marker, length) in MarkersIn(sql, dialect))
        {
            if (!literals.Any(x => x.Start < marker && marker + length < x.End))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The SQL with each run of whitespace between the dialect's tokens made one space, and none at its ends; every other
    /// token — string literals, quoted identifiers, keywords, numbers — kept as written. Null when the text cannot be read so,
    /// under the same conditions as <see cref="MarkersOnlyInLiterals"/> (an unknown dialect, SQL that does not tokenize, a
    /// disallowed character or a surrogate pair, a lexical rule the engine reads differently from the parser, tokens that do
    /// not cover the text one after another), and when the SQL holds a comment or a whitespace token covers anything but
    /// whitespace.
    /// </summary>
    public static string? WithWhitespaceCollapsed(string sql, string? dialect)
    {
        if (string.IsNullOrEmpty(sql) || SqlAst.IndexOfDisallowedCharacter(sql) >= 0 || sql.Any(char.IsSurrogate))
        {
            return null;
        }

        var parserDialect = SqlDialects.Resolve(dialect);
        if (parserDialect is GenericDialect || SqlReadOnlyAstValidator.RejectLexicalDifferences(sql, dialect, parserDialect) != null)
        {
            return null;
        }

        IList<Token> tokens;
        try
        {
            tokens = new Tokenizer().Tokenize(sql, parserDialect);
        }
        catch (Exception)
        {
            return null;
        }

        var lineStarts = LineStarts(sql);
        var builder = new System.Text.StringBuilder(sql.Length);
        var previous = 0;
        var spaceBefore = false;
        for (var i = 0; i < tokens.Count; i++)
        {
            var start = OffsetOf(tokens[i].Location, lineStarts, sql.Length);
            var end = i + 1 < tokens.Count ? OffsetOf(tokens[i + 1].Location, lineStarts, sql.Length) : sql.Length;
            if (start != previous || end <= start)
            {
                return null;
            }

            previous = end;
            if (tokens[i] is Whitespace whitespace)
            {
                if (whitespace.WhitespaceKind is WhitespaceKind.InlineComment or WhitespaceKind.MultilineComment
                    || !IsWhitespace(sql.AsSpan(start, end - start)))
                {
                    return null;
                }

                spaceBefore = builder.Length > 0;
                continue;
            }

            if (spaceBefore)
            {
                builder.Append(' ');
                spaceBefore = false;
            }

            builder.Append(sql, start, end - start);
        }

        return previous == sql.Length ? builder.ToString() : null;
    }

    /// <summary>
    /// The SQL with every value written into it — string literals of every kind and numbers — replaced by <c>?</c>, and every
    /// comment by a space, as the dialect's tokenizer reads it; keywords, names, operators and bind markers are kept. For SQL
    /// that is shown or exported for audit, which must not carry the values a statement was written with. When the text
    /// cannot be read so (an unknown dialect, SQL that does not tokenize, a disallowed character or a surrogate pair, a
    /// lexical rule the engine reads differently from the parser, tokens that do not cover the text one after another), it
    /// is masked conservatively instead: every single- or double-quoted span (a backslash escaping the next character, an
    /// unclosed quote running to the end), every dollar-quoted span, every number and every <c>--</c> or <c>/* */</c>
    /// comment.
    /// </summary>
    public static string MaskLiterals(string sql, string? dialect)
    {
        if (string.IsNullOrEmpty(sql))
        {
            return sql;
        }

        return MaskedByTokens(sql, dialect) ?? MaskedConservatively(sql);
    }

    /// <summary>
    /// The SQL with the text inside each string literal — between its opening and closing quotes, triple quotes or
    /// dollar-quote tags — replaced by spaces, as the dialect's tokenizer reads it; everything else stays as written: every
    /// comment (executable comments and hints included), quoted names, numbers, a literal's prefix and its quotes. For the
    /// regex guardrail's write and stacked-statement patterns, so a value such as <c>'please delete; drop this'</c> is not
    /// read as a statement. Unlike <see cref="MaskLiterals"/> it never touches a comment and has no fallback masking of its
    /// own: it returns false, and the caller judges the SQL as written, when the SQL cannot be read so — an unknown dialect,
    /// SQL that does not tokenize, a disallowed character or a surrogate pair, a lexical rule the engine reads differently
    /// from the parser, tokens that do not cover the text one after another each as its own text (the tokenizer misplaces
    /// the tokens after a PostgreSQL E'…' string, for one), a comment that does not end where the engine ends it, or a
    /// literal or quoted name whose end, computed from its own text by the engine's rules, is not where its token ends.
    /// Those rules: a doubled quote stays inside (BigQuery and Databricks do not double quotes, so there a doubled quote is
    /// not read), triple quotes only on BigQuery, dollar quotes only on PostgreSQL and DuckDB (tagged or not) and Snowflake
    /// (untagged), never right after a name.
    /// </summary>
    public static bool TryMaskStringLiterals(string sql, string? dialect, [NotNullWhen(true)] out string? masked)
    {
        masked = null;
        if (string.IsNullOrEmpty(sql) || SqlAst.IndexOfDisallowedCharacter(sql) >= 0 || sql.Any(char.IsSurrogate))
        {
            return false;
        }

        var parserDialect = SqlDialects.Resolve(dialect);
        if (parserDialect is GenericDialect || SqlReadOnlyAstValidator.RejectLexicalDifferences(sql, dialect, parserDialect) != null)
        {
            return false;
        }

        IList<Token> tokens;
        try
        {
            tokens = new Tokenizer().Tokenize(sql, parserDialect);
        }
        catch (Exception)
        {
            return false;
        }

        var lineStarts = LineStarts(sql);
        var text = new System.Text.StringBuilder(sql);
        var previous = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            var start = OffsetOf(tokens[i].Location, lineStarts, sql.Length);
            var end = i + 1 < tokens.Count ? OffsetOf(tokens[i + 1].Location, lineStarts, sql.Length) : sql.Length;
            if (start != previous || end <= start)
            {
                return false;
            }

            previous = end;
            if (tokens[i] is Whitespace { WhitespaceKind: WhitespaceKind.InlineComment or WhitespaceKind.MultilineComment } comment)
            {
                if (!CommentEndsWhereTheEngineEndsIt(sql, start, end, comment, dialect))
                {
                    return false;
                }

                continue;
            }

            if (tokens[i] is Whitespace)
            {
                if (!IsWhitespace(sql.AsSpan(start, end - start)))
                {
                    return false;
                }

                continue;
            }

            if (tokens[i] is Word && sql[start] is '"' or '`' or '[')
            {
                if (!QuotedNameEndsWhereTheEngineEndsIt(sql, start, end))
                {
                    return false;
                }

                continue;
            }

            // Every other token is its own text where its location puts it, so a location the tokenizer got wrong (it
            // misplaces the tokens after some literals) fails the read instead of moving a mask onto code.
            if (!IsStringLiteral(tokens[i]))
            {
                if (!sql.AsSpan(start, end - start).Equals(tokens[i].ToString(), StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                continue;
            }

            if (LiteralContent(sql, start, end, tokens[i], parserDialect) is not { } content)
            {
                return false;
            }

            for (var position = content.Start; position < content.End; position++)
            {
                text[position] = ' ';
            }
        }

        if (previous != sql.Length)
        {
            return false;
        }

        masked = text.ToString();

        return true;
    }

    private static string? MaskedByTokens(string sql, string? dialect)
    {
        if (SqlAst.IndexOfDisallowedCharacter(sql) >= 0 || sql.Any(char.IsSurrogate))
        {
            return null;
        }

        var parserDialect = SqlDialects.Resolve(dialect);
        if (parserDialect is GenericDialect || SqlReadOnlyAstValidator.RejectLexicalDifferences(sql, dialect, parserDialect) != null)
        {
            return null;
        }

        IList<Token> tokens;
        try
        {
            tokens = new Tokenizer().Tokenize(sql, parserDialect);
        }
        catch (Exception)
        {
            return null;
        }

        var lineStarts = LineStarts(sql);
        var builder = new System.Text.StringBuilder(sql.Length);
        var previous = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            var start = OffsetOf(tokens[i].Location, lineStarts, sql.Length);
            var end = i + 1 < tokens.Count ? OffsetOf(tokens[i + 1].Location, lineStarts, sql.Length) : sql.Length;
            if (start != previous || end <= start)
            {
                return null;
            }

            previous = end;
            if (IsStringLiteral(tokens[i]) || tokens[i] is Number)
            {
                builder.Append('?');
            }
            else if (tokens[i] is Whitespace { WhitespaceKind: WhitespaceKind.InlineComment or WhitespaceKind.MultilineComment })
            {
                builder.Append(' ');
            }
            else
            {
                builder.Append(sql, start, end - start);
            }
        }

        return previous == sql.Length ? builder.ToString() : null;
    }

    private static string MaskedConservatively(string sql)
    {
        var builder = new System.Text.StringBuilder(sql.Length);
        var position = 0;
        while (position < sql.Length)
        {
            var character = sql[position];
            var rest = sql.AsSpan(position);
            if (character is '\'' or '"')
            {
                position = EndOfQuoted(sql, position, character);
                builder.Append('?');
            }
            else if (character == '$' && DollarTagAt(sql, position) is { } tag)
            {
                var close = sql.IndexOf(tag, position + tag.Length, StringComparison.Ordinal);
                position = close < 0 ? sql.Length : close + tag.Length;
                builder.Append('?');
            }
            else if (rest.StartsWith("--"))
            {
                var lineBreak = sql.IndexOf('\n', position);
                position = lineBreak < 0 ? sql.Length : lineBreak;
                builder.Append(' ');
            }
            else if (rest.StartsWith("/*"))
            {
                var close = sql.IndexOf("*/", position + 2, StringComparison.Ordinal);
                position = close < 0 ? sql.Length : close + 2;
                builder.Append(' ');
            }
            else if (StartsNumber(sql, position))
            {
                while (position < sql.Length && (char.IsAsciiLetterOrDigit(sql[position]) || sql[position] == '.'))
                {
                    position++;
                }

                builder.Append('?');
            }
            else
            {
                builder.Append(character);
                position++;
            }
        }

        return builder.ToString();
    }

    // Past the quote that closes the span opened at `start`: a doubled quote stays inside, a backslash escapes the next
    // character; an unclosed quote runs to the end.
    private static int EndOfQuoted(string sql, int start, char quote)
    {
        var position = start + 1;
        while (position < sql.Length)
        {
            if (sql[position] == '\\')
            {
                position += 2;
            }
            else if (sql[position] != quote)
            {
                position++;
            }
            else if (position + 1 < sql.Length && sql[position + 1] == quote)
            {
                position += 2;
            }
            else
            {
                return position + 1;
            }
        }

        return sql.Length;
    }

    // `$$` or `$tag$` opening a dollar-quoted string; a bind marker such as `$1` is not one.
    private static string? DollarTagAt(string sql, int start)
    {
        var position = start + 1;
        while (position < sql.Length && (char.IsAsciiLetter(sql[position]) || sql[position] == '_'))
        {
            position++;
        }

        return position < sql.Length && sql[position] == '$' ? sql[start..(position + 1)] : null;
    }

    // A digit, or a dot before a digit, that does not continue a name or a bind marker.
    private static bool StartsNumber(string sql, int position)
    {
        var digitAt = sql[position] == '.' ? position + 1 : position;
        if (digitAt >= sql.Length || !char.IsAsciiDigit(sql[digitAt]))
        {
            return false;
        }

        return position == 0 || !(char.IsLetterOrDigit(sql[position - 1]) || sql[position - 1] is '_' or '$' or '@' or '#' or ':' or '.');
    }

    private static string Strip(string sql, string? dialect, bool lineCommentsOnly)
    {
        if (string.IsNullOrEmpty(sql) || !MayHoldComment(sql, dialect) || SqlAst.IndexOfDisallowedCharacter(sql) >= 0)
        {
            return sql;
        }

        var parserDialect = SqlDialects.Resolve(dialect);
        if (parserDialect is GenericDialect || SqlReadOnlyAstValidator.RejectLexicalDifferences(sql, dialect, parserDialect) != null)
        {
            return sql;
        }

        IList<Token> tokens;
        try
        {
            tokens = new Tokenizer().Tokenize(sql, parserDialect);
        }
        catch (Exception)
        {
            // Not tokenizable: the AST stage refuses it; the regex stage judges the text as written.
            return sql;
        }

        var lineStarts = LineStarts(sql);
        var spans = new List<(int Start, int End)>();
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i] is not Whitespace { WhitespaceKind: WhitespaceKind.InlineComment or WhitespaceKind.MultilineComment } comment)
            {
                continue;
            }

            // The comment's end is computed from its own text, never taken from the next token or the end of the input, and
            // that end must be exactly where the next token starts — or the end of the input for the last token. A comment
            // whose text does not match the SQL, or that the engine would end elsewhere, leaves the SQL as written.
            var start = OffsetOf(tokens[i].Location, lineStarts, sql.Length);
            var text = comment.ToString();
            var end = start + text.Length;
            var next = i + 1 < tokens.Count ? OffsetOf(tokens[i + 1].Location, lineStarts, sql.Length) : sql.Length;
            if (start < 0
                || end > sql.Length
                || end != next
                || !StartsComment(sql, start)
                || !sql.AsSpan(start, text.Length).SequenceEqual(text)
                || !EndsWhereTheEngineEndsIt(sql, start, end, comment.WhitespaceKind, dialect))
            {
                return sql;
            }

            if (IsExecutableComment(sql, start) || (lineCommentsOnly && comment.WhitespaceKind == WhitespaceKind.MultilineComment))
            {
                continue;
            }

            if (comment.WhitespaceKind == WhitespaceKind.MultilineComment
                && !SqlDialects.NestsBlockComments(dialect)
                && (comment.Value ?? "").Contains("/*", StringComparison.Ordinal))
            {
                return sql;
            }

            spans.Add((start, end));
        }

        if (spans.Count == 0)
        {
            return sql;
        }

        var builder = new System.Text.StringBuilder(sql.Length);
        var position = 0;
        foreach (var (start, end) in spans)
        {
            builder.Append(sql, position, start - position);
            builder.Append(' ');
            position = end;
        }

        builder.Append(sql, position, sql.Length - position);

        return builder.ToString();
    }

    // A line comment runs to its first line break, which it keeps, or to the end of the input. A block comment ends at the
    // first `*/` after its opening `/*` on an engine that does not nest comments, and where its nesting depth returns to
    // zero on one that does — each marker read as two characters of its own, as PostgreSQL reads them.
    private static bool EndsWhereTheEngineEndsIt(string sql, int start, int end, WhitespaceKind kind, string? dialect)
    {
        if (kind == WhitespaceKind.InlineComment)
        {
            var lineBreak = sql.IndexOf('\n', start, end - start);

            return lineBreak < 0 ? end == sql.Length : lineBreak == end - 1;
        }

        if (!sql.AsSpan(start).StartsWith("/*"))
        {
            return false;
        }

        if (!SqlDialects.NestsBlockComments(dialect))
        {
            return sql.IndexOf("*/", start + 2, StringComparison.Ordinal) == end - 2;
        }

        var depth = 1;
        var position = start + 2;
        while (position + 1 < end)
        {
            if (sql[position] == '/' && sql[position + 1] == '*')
            {
                depth++;
                position += 2;
            }
            else if (sql[position] == '*' && sql[position + 1] == '/')
            {
                depth--;
                position += 2;
                if (depth == 0)
                {
                    return position == end;
                }
            }
            else
            {
                position++;
            }
        }

        return false;
    }

    // A comment token read as Strip reads one: its own text matches the SQL from where it starts, ends where the engine ends
    // it and directly before the next token (`next`), and a block comment holds no other `/*` on an engine that does not
    // nest them.
    private static bool CommentEndsWhereTheEngineEndsIt(string sql, int start, int next, Whitespace comment, string? dialect)
    {
        var text = comment.ToString();
        var end = start + text.Length;
        if (end > sql.Length
            || end != next
            || !StartsComment(sql, start)
            || !sql.AsSpan(start, text.Length).SequenceEqual(text)
            || !EndsWhereTheEngineEndsIt(sql, start, end, comment.WhitespaceKind, dialect))
        {
            return false;
        }

        return comment.WhitespaceKind != WhitespaceKind.MultilineComment
            || SqlDialects.NestsBlockComments(dialect)
            || !(comment.Value ?? "").Contains("/*", StringComparison.Ordinal);
    }

    // A quoted name (`"…"`, `` `…` ``, `[…]`) ends at its first closing quote that is not doubled.
    private static bool QuotedNameEndsWhereTheEngineEndsIt(string sql, int start, int end)
    {
        var close = sql[start] == '[' ? ']' : sql[start];

        return EndOfDoubledQuote(sql, start + 1, close) is { } closeAt && closeAt + 1 == end;
    }

    // Where the text inside a string literal token starts and ends, computed from the literal's own text by the engine's
    // rules; null when the token does not open and close where the engine opens and closes a literal there. The prefix
    // (N, E, X, B, r, b, rb, …) is at most two letters and stays, as do the quotes.
    private static (int Start, int End)? LiteralContent(string sql, int start, int end, Token token, Dialect dialect)
    {
        if (token is DollarQuotedString)
        {
            return DollarQuotedContent(sql, start, end, dialect);
        }

        // A binary constant written 0x… (T-SQL, MySQL) holds no quote and nothing to blank.
        if (token is HexStringLiteral && IsBinaryConstant(sql.AsSpan(start, end - start)))
        {
            return (end, end);
        }

        var quoteAt = start;
        while (quoteAt < end && char.IsAsciiLetter(sql[quoteAt]))
        {
            quoteAt++;
        }

        if (quoteAt - start > 2 || quoteAt >= end || sql[quoteAt] is not ('\'' or '"'))
        {
            return null;
        }

        var quote = sql[quoteAt];
        var triple = new string(quote, 3);
        if (dialect is BigQueryDialect && sql.AsSpan(quoteAt).StartsWith(triple))
        {
            var tripleClose = sql.IndexOf(triple, quoteAt + 3, StringComparison.Ordinal);

            return tripleClose >= 0 && tripleClose + 3 == end ? (quoteAt + 3, tripleClose) : null;
        }

        // BigQuery and Databricks end a literal at its next quote: a doubled quote there is two literals (or a triple quote),
        // which is not read.
        if (dialect is BigQueryDialect or DatabricksDialect)
        {
            var close = sql.IndexOf(quote, quoteAt + 1);
            var doubled = close >= 0 && close + 1 < sql.Length && sql[close + 1] == quote;

            return close >= 0 && !doubled && close + 1 == end ? (quoteAt + 1, close) : null;
        }

        return EndOfDoubledQuote(sql, quoteAt + 1, quote) is { } closeAt && closeAt + 1 == end ? (quoteAt + 1, closeAt) : null;
    }

    // `$$…$$` or `$tag$…$tag$` ends at the first repeat of its opening tag (compared exactly, as the engine does). Only
    // PostgreSQL and DuckDB have dollar quotes, tagged or not, and Snowflake untagged; a tag does not start with a digit, and
    // a `$` right after a name's character belongs to the name.
    private static (int Start, int End)? DollarQuotedContent(string sql, int start, int end, Dialect dialect)
    {
        if (dialect is not (PostgreSqlDialect or DuckDbDialect or SnowflakeDialect)
            || sql[start] != '$'
            || (start > 0 && (char.IsLetterOrDigit(sql[start - 1]) || sql[start - 1] is '_' or '$')))
        {
            return null;
        }

        var tagEnd = start + 1;
        while (tagEnd < end && (char.IsAsciiLetterOrDigit(sql[tagEnd]) || sql[tagEnd] == '_'))
        {
            tagEnd++;
        }

        var tagLength = tagEnd + 1 - start;
        if (tagEnd >= end
            || sql[tagEnd] != '$'
            || (tagLength > 2 && (dialect is SnowflakeDialect || char.IsAsciiDigit(sql[start + 1]))))
        {
            return null;
        }

        var close = sql.IndexOf(sql.Substring(start, tagLength), tagEnd + 1, StringComparison.Ordinal);

        return close >= 0 && close + tagLength == end ? (tagEnd + 1, close) : null;
    }

    private static bool IsBinaryConstant(ReadOnlySpan<char> text)
    {
        if (text.Length < 2 || text[0] != '0' || text[1] is not ('x' or 'X'))
        {
            return false;
        }

        foreach (var character in text[2..])
        {
            if (!char.IsAsciiHexDigit(character))
            {
                return false;
            }
        }

        return true;
    }

    // The index of the quote that closes a quoted span whose text starts at `from`: the first `close` not followed by
    // another one (a doubled quote stays inside); null when it never closes.
    private static int? EndOfDoubledQuote(string sql, int from, char close)
    {
        var position = from;
        while (position < sql.Length)
        {
            var next = sql.IndexOf(close, position);
            if (next < 0)
            {
                return null;
            }

            if (next + 1 < sql.Length && sql[next + 1] == close)
            {
                position = next + 2;
                continue;
            }

            return next;
        }

        return null;
    }

    private static bool MayHoldComment(string sql, string? dialect)
    {
        return sql.Contains("/*", StringComparison.Ordinal) || SqlDialects.HasLineCommentMarker(sql, dialect);
    }

    // Every position a comment marker starts at, with the marker's length: `/*` and `--` everywhere, `#` where the dialect
    // reads it as a comment (MySQL, BigQuery), `//` where it does (Snowflake).
    private static IEnumerable<(int Offset, int Length)> MarkersIn(string sql, string? dialect)
    {
        var parserDialect = SqlDialects.Resolve(dialect);
        var hash = parserDialect is MySqlDialect or BigQueryDialect;
        var slashes = parserDialect is SnowflakeDialect;
        for (var i = 0; i < sql.Length; i++)
        {
            var rest = sql.AsSpan(i);
            if (rest.StartsWith("/*") || rest.StartsWith("--") || (slashes && rest.StartsWith("//")))
            {
                yield return (i, 2);
            }
            else if (hash && sql[i] == '#')
            {
                yield return (i, 1);
            }
        }
    }

    private static bool IsStringLiteral(Token token)
    {
        return token is SingleQuotedString
            or DoubleQuotedString
            or NationalStringLiteral
            or EscapedStringLiteral
            or HexStringLiteral
            or DollarQuotedString
            or RawStringLiteral
            or SingleQuotedRawStringLiteral
            or DoubleQuotedRawStringLiteral
            or SingleQuotedByteStringLiteral
            or DoubleQuotedByteStringLiteral
            or TripleSingleQuotedString
            or TripleDoubleQuotedString
            or TripleSingleQuotedRawStringLiteral
            or TripleDoubleQuotedRawStringLiteral
            or TripleSingleQuotedByteStringLiteral
            or TripleDoubleQuotedByteStringLiteral
            or UnicodeStringLiteral;
    }

    // A literal's text opens with its quote (after a prefix of up to two letters, or U&, as in N'…', E'…', U&'…', rb'…')
    // and closes with the same quote; a dollar-quoted string opens and closes with `$`.
    private static bool IsQuotedSpan(string sql, int start, int end)
    {
        var quoteAt = start;
        while (quoteAt < end && (char.IsAsciiLetter(sql[quoteAt]) || sql[quoteAt] == '&'))
        {
            quoteAt++;
        }

        if (quoteAt >= end - 1 || quoteAt - start > 2)
        {
            return false;
        }

        var quote = sql[quoteAt];

        return quote is '\'' or '"' or '$' && sql[end - 1] == quote;
    }

    private static bool IsWhitespace(ReadOnlySpan<char> text)
    {
        foreach (var character in text)
        {
            if (!char.IsWhiteSpace(character))
            {
                return false;
            }
        }

        return true;
    }

    private static bool StartsComment(string sql, int offset)
    {
        var rest = sql.AsSpan(offset);

        return rest.StartsWith("--") || rest.StartsWith("/*") || rest.StartsWith("//") || rest.StartsWith("#");
    }

    private static bool IsExecutableComment(string sql, int offset)
    {
        var rest = sql.AsSpan(offset);

        return rest.StartsWith("/*!") || rest.StartsWith("/*+");
    }

    private static int OffsetOf(Location location, List<int> lineStarts, int length)
    {
        var line = location.Line;
        if (line < 1 || line > lineStarts.Count)
        {
            return -1;
        }

        var offset = lineStarts[(int)line - 1] + (int)location.Column - 1;

        return offset >= 0 && offset <= length ? offset : -1;
    }

    private static List<int> LineStarts(string sql)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < sql.Length; i++)
        {
            if (sql[i] == '\n')
            {
                starts.Add(i + 1);
            }
        }

        return starts;
    }
}
