using System.Text;

namespace Beacon.Core.KnowledgeSources.Uploads;

/// <summary>
/// Writes text that is not Markdown so that it reads as itself in Markdown: what a Word document's author typed never
/// becomes a heading, a list, a table, emphasis, code, HTML, a link or an image. Only characters that would change
/// something are escaped, so <c>snake_case</c>, <c>a &lt; b</c> and a web address stay as written.
/// </summary>
internal static class MarkdownText
{
    // The longest name of an HTML entity, with room to spare.
    private const int MaxEntity = 34;

    // One more opens a block of code.
    private const int MaxIndent = 3;

    /// <summary>The lines of a paragraph. They keep their indent, unless it would make them code: deep, after an empty line.</summary>
    public static string Paragraph(string text)
    {
        var lines = text.Split('\n');
        var afterEmpty = true;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimStart();
            var indent = lines[i].Length - line.Length;
            lines[i] = new string(' ', afterEmpty ? Math.Min(indent, MaxIndent) : indent) + Line(line);
            afterEmpty = line.Length == 0;
        }

        return string.Join('\n', lines);
    }

    /// <summary>One line after a list marker, where a block may start again and brackets make a check box.</summary>
    public static string Item(string text)
    {
        var isCheckBox = text.Length > 3 && text[0] == '[' && text[2] == ']' && char.IsWhiteSpace(text[3]);

        return isCheckBox ? "\\" + Inline(text) : Line(text);
    }

    /// <summary>One line after a heading's number signs, of which more may follow it.</summary>
    public static string Heading(string text)
    {
        var last = text.TrimEnd('#').Length;
        var closes = last < text.Length && (last == 0 || char.IsWhiteSpace(text[last - 1]));

        return closes ? Inline(text[..last]) + "\\" + text[last..] : Inline(text);
    }

    /// <summary>One line in a cell of a table.</summary>
    public static string Cell(string text) => Inline(text, true);

    private static string Line(string text)
    {
        var at = BlockMarker(text);
        if (at < 0)
        {
            return Inline(text);
        }

        var rest = Inline(text[at..]);

        return text[..at] + (rest[0] == '\\' ? string.Empty : "\\") + rest;
    }

    // Where the text would open a block, or turn the line above into a heading or a table; -1 when it does neither.
    private static int BlockMarker(string text)
    {
        if (text.Length == 0)
        {
            return -1;
        }

        if (text[0] == '>'
            || (text[0] == '#' && text.TrimStart('#') is var title && text.Length - title.Length <= 6 && EndsAt(title, 0))
            || (text[0] is '-' or '+' or '*' && EndsAt(text, 1))
            || text.StartsWith("~~~", StringComparison.Ordinal)
            || IsRule(text)
            || (text.Contains('-') && text.All(x => x is '|' or ':' or '-' || char.IsWhiteSpace(x))))
        {
            return 0;
        }

        var digits = text
            .TakeWhile(char.IsAsciiDigit)
            .Count();

        return digits is >= 1 and <= 9 && digits < text.Length && text[digits] is '.' or ')' && EndsAt(text, digits + 1) ? digits : -1;
    }

    private static bool IsRule(string text)
    {
        return text[0] is '=' or '-' or '_' or '*' && text.All(x => x == text[0] || char.IsWhiteSpace(x));
    }

    private static bool EndsAt(string text, int index) => index >= text.Length || char.IsWhiteSpace(text[index]);

    private static string Inline(string text, bool inCell = false)
    {
        var escaped = new StringBuilder(text.Length);
        var brokenBefore = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var scheme = AddressPrefix(text, i);
            if (scheme > 0)
            {
                // A reader makes a link of an address and takes a backslash in it for a part of it. So one that needs none
                // stays whole, and another is kept from becoming a link. What was found is not looked for again.
                var (end, isPlain) = i < brokenBefore ? (brokenBefore, false) : AddressEnd(text, i);
                if (isPlain)
                {
                    var address = text[i..end];
                    escaped.Append(inCell ? address.Replace("|", "\\|", StringComparison.Ordinal) : address);
                    i = end - 1;
                    continue;
                }

                brokenBefore = end;
                escaped.Append(text, i, scheme).Append('\\').Append(text[i + scheme]);
                i += scheme;
                continue;
            }

            var character = text[i];
            if (character is '*' or '_' or '~')
            {
                var end = i;
                while (end < text.Length && text[end] == character)
                {
                    end++;
                }

                var mark = Emphasises(text, i, end) ? $"\\{character}" : character.ToString();
                for (; i < end; i++)
                {
                    escaped.Append(mark);
                }

                i--;
                continue;
            }

            if (IsMarkup(text, i, inCell))
            {
                escaped.Append('\\');
            }

            escaped.Append(character);
        }

        return escaped.ToString();
    }

    private static bool IsMarkup(string text, int index, bool inCell)
    {
        var next = index + 1 < text.Length ? text[index + 1] : '\0';

        return text[index] switch
        {
            '`' => true,
            '|' => inCell,
            '\\' => next == '\0' || (char.IsAscii(next) && !char.IsAsciiLetterOrDigit(next) && !char.IsWhiteSpace(next)),
            '<' => next is not ('\0' or '=') && !char.IsWhiteSpace(next),
            // A link, an image, or what a link elsewhere would refer to: each needs the closing bracket.
            ']' => next is '(' or ':',
            '&' => IsEntity(text, index),
            _ => false
        };
    }

    // A run of marks with space on both sides is text, and so is an underscore inside a word.
    private static bool Emphasises(string text, int start, int end)
    {
        var before = start == 0 ? ' ' : text[start - 1];
        var after = end == text.Length ? ' ' : text[end];
        var isInWord = text[start] == '_' && char.IsLetterOrDigit(before) && char.IsLetterOrDigit(after);

        return !isInWord && !(char.IsWhiteSpace(before) && char.IsWhiteSpace(after));
    }

    // What a reader turns into a link without any markup: how far its first special character is, 0 when it is none.
    private static int AddressPrefix(string text, int index)
    {
        return text[index] switch
        {
            'h' or 'H' when StartsWith(text, index, "https://") => "https".Length,
            'h' or 'H' when StartsWith(text, index, "http://") => "http".Length,
            'f' or 'F' when StartsWith(text, index, "ftp://") => "ftp".Length,
            'w' or 'W' when StartsWith(text, index, "www.") => "www".Length,
            _ => 0
        };
    }

    // Its end, or where it holds what must be escaped. The punctuation it ends in is not part of the link, so no mark may
    // stand there; and readers do not agree about one that starts inside a word.
    private static (int End, bool IsPlain) AddressEnd(string text, int start)
    {
        if (start > 0 && char.IsLetterOrDigit(text[start - 1]))
        {
            return (start, false);
        }

        var endsInMark = false;
        for (var i = start; i < text.Length; i++)
        {
            if (IsMarkup(text, i, false))
            {
                return (i, false);
            }

            if (text[i] == '<' || char.IsWhiteSpace(text[i]))
            {
                return (i, !endsInMark);
            }

            endsInMark = text[i] is '*' or '_' or '~' || (endsInMark && char.IsPunctuation(text[i]));
        }

        return (text.Length, !endsInMark);
    }

    private static bool StartsWith(string text, int index, string prefix)
        => string.Compare(text, index, prefix, 0, prefix.Length, StringComparison.OrdinalIgnoreCase) == 0
            && index + prefix.Length < text.Length
            && (char.IsAsciiLetterOrDigit(text[index + prefix.Length]) || text[index + prefix.Length] == '-');

    private static bool IsEntity(string text, int index)
    {
        for (var i = index + 1; i < text.Length && i <= index + MaxEntity; i++)
        {
            if (text[i] == ';')
            {
                return i > index + 1;
            }

            if (!char.IsAsciiLetterOrDigit(text[i]) && !(text[i] == '#' && i == index + 1))
            {
                return false;
            }
        }

        return false;
    }
}
