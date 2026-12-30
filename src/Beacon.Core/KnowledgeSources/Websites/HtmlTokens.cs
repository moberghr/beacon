using System.Net;

namespace Beacon.Core.KnowledgeSources.Websites;

internal enum HtmlTokenKind
{
    Text = 0,
    Start = 1,
    End = 2
}

/// <summary>One tag or run of text; a start tag names the index of the tag that closes it, -1 when nothing does.</summary>
internal sealed class HtmlToken
{
    public required HtmlTokenKind Kind { get; init; }

    /// <summary>The element's name in lower case; empty for text.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>The text with its character references read; empty for a tag.</summary>
    public string Text { get; init; } = string.Empty;

    public IReadOnlyDictionary<string, string>? Attributes { get; init; }

    public int End { get; set; } = -1;

    public string? Attribute(string name) => Attributes?.GetValueOrDefault(name);
}

/// <summary>
/// Reads HTML as it is found on the web into a flat list of tags and text. Never fails on broken markup and passes over the
/// text once, whatever it holds; scripts, styles and comments give no text. No tree is built, so nesting costs nothing: each
/// start tag only knows the end tag of the same name that closes it.
/// </summary>
internal static class HtmlTokens
{
    /// <summary>More tags and texts than any real page holds; a page past it is refused as unreadable.</summary>
    internal const int MaxTokens = 500_000;

    // Their content is text up to their own end tag, whatever it looks like.
    private static readonly HashSet<string> RawElements = ["script", "style", "textarea", "title", "xmp", "iframe", "noembed", "noframes"];

    private static readonly HashSet<string> VoidElements =
        ["area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr"];

    private static readonly HashSet<string> KeptAttributes =
        ["href", "name", "content", "http-equiv", "charset", "rel", "role", "hidden", "aria-hidden", "style"];

    public static List<HtmlToken> Read(string html)
    {
        var tokens = new List<HtmlToken>();
        var open = new Dictionary<string, Stack<int>>(StringComparer.Ordinal);
        var at = 0;
        while (at < html.Length)
        {
            if (tokens.Count >= MaxTokens)
            {
                throw WebsiteRequestException.Unreadable();
            }

            var tag = NextTag(html, at);
            if (tag > at)
            {
                AddText(tokens, html[at..tag]);
            }

            if (tag >= html.Length)
            {
                break;
            }

            at = html[tag + 1] switch
            {
                '!' or '?' => AfterDeclaration(html, tag),
                '/' => ReadEnd(html, tag, tokens, open),
                _ => ReadStart(html, tag, tokens, open)
            };
        }

        return tokens;
    }

    // The next '<' that starts a tag, a comment or a declaration; any other is text.
    private static int NextTag(string html, int from)
    {
        for (var i = html.IndexOf('<', from); i >= 0 && i + 1 < html.Length; i = html.IndexOf('<', i + 1))
        {
            if (char.IsAsciiLetter(html[i + 1]) || html[i + 1] is '!' or '?' or '/')
            {
                return i;
            }
        }

        return html.Length;
    }

    private static int AfterDeclaration(string html, int tag)
    {
        var isComment = string.CompareOrdinal(html, tag, "<!--", 0, 4) == 0;
        var end = isComment
            ? html.IndexOf("-->", Math.Min(tag + 2, html.Length), StringComparison.Ordinal)
            : html.IndexOf('>', tag);

        return end < 0 ? html.Length : end + (isComment ? 3 : 1);
    }

    private static int ReadEnd(string html, int tag, List<HtmlToken> tokens, Dictionary<string, Stack<int>> open)
    {
        var name = NameAt(html, tag + 2);
        var close = html.IndexOf('>', tag);
        if (name.Length > 0)
        {
            if (open.TryGetValue(name, out var starts) && starts.TryPop(out var start))
            {
                tokens[start].End = tokens.Count;
            }

            tokens.Add(new HtmlToken { Kind = HtmlTokenKind.End, Name = name });
        }

        return close < 0 ? html.Length : close + 1;
    }

    private static int ReadStart(string html, int tag, List<HtmlToken> tokens, Dictionary<string, Stack<int>> open)
    {
        var name = NameAt(html, tag + 1);
        var (attributes, after) = ReadAttributes(html, tag + 1 + name.Length);
        var index = tokens.Count;
        var token = new HtmlToken { Kind = HtmlTokenKind.Start, Name = name, Attributes = attributes };
        tokens.Add(token);
        if (VoidElements.Contains(name))
        {
            return after;
        }

        if (!RawElements.Contains(name))
        {
            if (!open.TryGetValue(name, out var starts))
            {
                starts = new Stack<int>();
                open[name] = starts;
            }

            starts.Push(index);

            return after;
        }

        var end = html.IndexOf("</" + name, after, StringComparison.OrdinalIgnoreCase);
        var content = html[after..(end < 0 ? html.Length : end)];
        if (name == "title")
        {
            AddText(tokens, content);
        }

        token.End = tokens.Count;
        tokens.Add(new HtmlToken { Kind = HtmlTokenKind.End, Name = name });
        var close = end < 0 ? -1 : html.IndexOf('>', end);

        return close < 0 ? html.Length : close + 1;
    }

    private static (Dictionary<string, string>? Attributes, int After) ReadAttributes(string html, int from)
    {
        Dictionary<string, string>? attributes = null;
        var at = from;
        while (at < html.Length)
        {
            if (html[at] == '>')
            {
                return (attributes, at + 1);
            }

            if (char.IsWhiteSpace(html[at]) || html[at] == '/')
            {
                at++;
                continue;
            }

            var start = at;
            at++;
            while (at < html.Length && html[at] is not ('=' or '>' or '/') && !char.IsWhiteSpace(html[at]))
            {
                at++;
            }

            var name = html[start..at].ToLowerInvariant();
            at = SkipSpace(html, at);
            var value = string.Empty;
            if (at < html.Length && html[at] == '=')
            {
                (value, at) = ReadValue(html, SkipSpace(html, at + 1));
            }

            if (KeptAttributes.Contains(name))
            {
                attributes ??= new Dictionary<string, string>(StringComparer.Ordinal);
                attributes.TryAdd(name, WebUtility.HtmlDecode(value));
            }
        }

        return (attributes, html.Length);
    }

    private static (string Value, int After) ReadValue(string html, int at)
    {
        if (at >= html.Length)
        {
            return (string.Empty, at);
        }

        if (html[at] is '"' or '\'')
        {
            var close = html.IndexOf(html[at], at + 1);

            return close < 0 ? (string.Empty, html.Length) : (html[(at + 1)..close], close + 1);
        }

        var end = at;
        while (end < html.Length && html[end] != '>' && !char.IsWhiteSpace(html[end]))
        {
            end++;
        }

        return (html[at..end], end);
    }

    private static int SkipSpace(string html, int at)
    {
        while (at < html.Length && char.IsWhiteSpace(html[at]))
        {
            at++;
        }

        return at;
    }

    private static string NameAt(string html, int from)
    {
        var end = from;
        while (end < html.Length && html[end] is not ('>' or '/') && !char.IsWhiteSpace(html[end]))
        {
            end++;
        }

        return html[from..end].ToLowerInvariant();
    }

    private static void AddText(List<HtmlToken> tokens, string text)
    {
        tokens.Add(new HtmlToken { Kind = HtmlTokenKind.Text, Text = WebUtility.HtmlDecode(text) });
    }
}
