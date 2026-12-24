using System.Text;

namespace Beacon.Core.KnowledgeSources.Uploads;

/// <summary>
/// Writes text that is not Markdown so that it reads as itself in Markdown: what a Word document's author typed never
/// becomes a heading, a list, a table, emphasis, code, HTML, a link or an image. Only characters that would change
/// something are escaped, so <c>snake_case</c>, <c>a &lt; b</c> and a web address stay as written. What a space, a letter
/// and the end of an address are is what the page's renderer takes for them, which runs in JavaScript: a backslash that .NET
/// puts after an address, and the renderer still in it, escapes nothing. <c>TypedMarkupTests</c> holds the two together.
/// </summary>
internal static class MarkdownText
{
    // One more opens a block of code.
    private const int MaxIndent = 3;

    /// <summary>
    /// The text without the characters that are a space or end a line on one side only: a next line or a line or paragraph
    /// separator is a space, and a zero-width no-break space is nothing. Goes before everything else here.
    /// </summary>
    public static string Normalize(string text)
    {
        return text
            .Replace('\u0085', ' ')
            .Replace('\u2028', ' ')
            .Replace('\u2029', ' ')
            .Replace("\uFEFF", string.Empty, StringComparison.Ordinal);
    }

    /// <summary>The lines of a paragraph. They keep their indent, unless it would make them code: deep, after an empty line.</summary>
    public static string Paragraph(string text)
    {
        var lines = text.Split('\n');
        var afterEmpty = true;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = TrimStart(lines[i]);
            var indent = lines[i].Length - line.Length;
            lines[i] = new string(' ', afterEmpty ? Math.Min(indent, MaxIndent) : indent) + Line(line);
            afterEmpty = line.Length == 0;
        }

        return string.Join('\n', lines);
    }

    /// <summary>One line after a list marker, where a block may start again and brackets make a check box.</summary>
    public static string Item(string text)
    {
        var isCheckBox = text.Length > 3 && text[0] == '[' && text[2] == ']' && IsSpace(text[3]);

        return isCheckBox ? "\\" + Inline(text) : Line(text);
    }

    /// <summary>One line after a heading's number signs, of which more may follow it.</summary>
    public static string Heading(string text)
    {
        var last = text.TrimEnd('#').Length;
        var closes = last < text.Length && (last == 0 || IsSpace(text[last - 1]));

        return closes ? Inline(text[..last]) + "\\" + text[last..] : Inline(text);
    }

    /// <summary>One line in a cell of a table.</summary>
    public static string Cell(string text) => Inline(text, true);

    private static string TrimStart(string line)
    {
        var start = 0;
        while (start < line.Length && IsSpace(line[start]))
        {
            start++;
        }

        return line[start..];
    }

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
            || (text.Contains('-') && text.All(x => x is '|' or ':' or '-' || IsSpace(x))))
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
        return text[0] is '=' or '-' or '_' or '*' && text.All(x => x == text[0] || IsSpace(x));
    }

    private static bool EndsAt(string text, int index) => index >= text.Length || IsSpace(text[index]);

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
            '\\' => next == '\0' || (char.IsAscii(next) && !char.IsAsciiLetterOrDigit(next) && !IsSpace(next)),
            '<' => next is not ('\0' or '=') && !IsSpace(next),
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

        return !isInWord && !(IsSpace(before) && IsSpace(after));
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
    // stand there; nor anywhere in one that may not become a link, or whose link stops at a bracket nobody closed.
    private static (int End, bool IsPlain) AddressEnd(string text, int start)
    {
        var isLink = StartsLink(text, start);
        var (endsInMark, hasMark, isOpen) = (false, false, false);
        for (var i = start; i < text.Length; i++)
        {
            if (IsMarkup(text, i, false))
            {
                return (i, false);
            }

            if (text[i] == '<' || IsSpace(text[i]))
            {
                return (i, IsPlain());
            }

            var isMark = text[i] is '*' or '_' or '~';
            hasMark |= isMark;
            endsInMark = isMark || (endsInMark && char.IsPunctuation(text[i]));
            isOpen = text[i] == '(' || (isOpen && text[i] != ')');
        }

        return (text.Length, IsPlain());

        bool IsPlain() => isLink && !isOpen ? !endsInMark : !hasMark;
    }

    // A reader takes an address for a link only after certain characters: no letter or digit before a scheme, and before
    // "www." only a space or one of four marks.
    private static bool StartsLink(string text, int start)
    {
        if (start == 0)
        {
            return true;
        }

        var before = text[start - 1];

        return text[start] is 'w' or 'W'
            ? IsSpace(before) || before is '*' or '_' or '~' or '('
            : !char.IsLetterOrDigit(before) && !char.IsSurrogate(before);
    }

    // What JavaScript's \s matches. .NET also counts U+0085, and not U+FEFF.
    private static bool IsSpace(char character) => character == '\uFEFF' || (character != '\u0085' && char.IsWhiteSpace(character));

    private static bool StartsWith(string text, int index, string prefix)
        => string.Compare(text, index, prefix, 0, prefix.Length, StringComparison.OrdinalIgnoreCase) == 0
            && index + prefix.Length < text.Length
            && (char.IsAsciiLetterOrDigit(text[index + prefix.Length]) || text[index + prefix.Length] == '-');

    // Any length: a browser also reads the start of a longer name. The search ends at the next '&', so it stays linear.
    private static bool IsEntity(string text, int index)
    {
        for (var i = index + 1; i < text.Length; i++)
        {
            if (text[i] == ';')
            {
                return i > index + 1;
            }

            if (!char.IsAsciiLetterOrDigit(text[i]) && text[i] != '_' && !(text[i] == '#' && i == index + 1))
            {
                return false;
            }
        }

        return false;
    }
}
