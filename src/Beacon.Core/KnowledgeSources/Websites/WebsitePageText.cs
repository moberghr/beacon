using System.Globalization;
using System.Text;
using Beacon.Core.KnowledgeSources.Uploads;

namespace Beacon.Core.KnowledgeSources.Websites;

/// <summary>
/// What a page says: its title, its text as Markdown (empty when it has none), the addresses it links to as written, resolved
/// against its <c>base</c>, and whether it asks not to be indexed or its links not to be followed.
/// </summary>
internal sealed record WebsitePageText(string Title, string Markdown, IReadOnlyList<string> Links, bool NoIndex, bool NoFollow)
{
    // What the title column holds.
    private const int MaxTitleLength = 500;

    /// <summary>The most different links kept of one page.</summary>
    internal const int MaxLinks = 20_000;

    /// <summary>Whether the page has more links than are kept.</summary>
    public bool HasMoreLinks { get; private init; }

    // The compiler-generated ToString would print the page.
    public override string ToString() => nameof(WebsitePageText);

    /// <summary>
    /// Reads <paramref name="body"/> as HTML. The text is that of the page's <c>main</c>, else of its one <c>article</c>,
    /// else of the whole page, without navigation, banners, footers, sidebars, controls and hidden parts. Headings, lists,
    /// tables and preformatted text keep their form; everything else is plain text, escaped so that nothing on the page
    /// becomes markup, a link or an image (<see cref="MarkdownText"/>). <paramref name="robotsHeader"/> is the answer's
    /// <c>X-Robots-Tag</c>.
    /// </summary>
    public static WebsitePageText Read(byte[] body, string? charset, Uri address, IReadOnlyList<string>? robotsHeader = null)
    {
        var tokens = HtmlTokens.Read(Decode(body, charset));
        var noIndex = false;
        var noFollow = false;
        foreach (var header in robotsHeader ?? [])
        {
            Apply(HeaderDirectives(header));
        }

        var pageTitle = string.Empty;
        Uri? baseAddress = null;
        var links = new List<string>();
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Kind != HtmlTokenKind.Start)
            {
                continue;
            }

            switch (token.Name)
            {
                case "title" when pageTitle.Length == 0 && tokens[i + 1].Kind == HtmlTokenKind.Text:
                    pageTitle = OneLine(tokens[i + 1].Text);
                    break;
                case "meta" when token.Attribute("name")?.Trim() is { } name
                    && (name.Equals("robots", StringComparison.OrdinalIgnoreCase) || name.Equals(WebsiteRobots.ProductToken, StringComparison.OrdinalIgnoreCase)):
                    Apply(token.Attribute("content") ?? string.Empty);
                    break;
                case "base" when baseAddress == null && token.Attribute("href") is { } href:
                    baseAddress = BaseOf(address, href.Trim());
                    break;
                case "a" or "area" when token.Attribute("href") is { } href && !IsNoFollow(token.Attribute("rel")):
                    links.Add(href.Trim());
                    break;
            }
        }

        var (heading, markdown) = new WebsitePageWriter(tokens).Write();
        var title = heading.Length > 0 ? heading : pageTitle;
        if (title.Length == 0)
        {
            title = WebsiteAddress.PathOf(address);
        }

        var resolved = Resolved(links, baseAddress ?? address);

        return new WebsitePageText(Cut(title), markdown, resolved.Take(MaxLinks).ToList(), noIndex, noFollow)
        {
            HasMoreLinks = resolved.Count > MaxLinks
        };

        void Apply(string directives)
        {
            foreach (var directive in directives.Split(',', StringSplitOptions.TrimEntries))
            {
                var isNone = directive.Equals("none", StringComparison.OrdinalIgnoreCase);
                noIndex |= isNone || directive.Equals("noindex", StringComparison.OrdinalIgnoreCase);
                noFollow |= isNone || directive.Equals("nofollow", StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    /// <summary>The text on one line, without control characters and halves of characters, which a database refuses.</summary>
    internal static string OneLine(string text)
    {
        var line = new StringBuilder(text.Length);
        AppendTo(line, text);

        return line.ToString().Trim();
    }

    /// <summary>Appends <paramref name="text"/> with each run of spaces and line ends as one space.</summary>
    internal static void AppendTo(StringBuilder line, string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var character = text[i];
            if (char.IsWhiteSpace(character))
            {
                if (line.Length > 0 && line[^1] is not (' ' or '\n'))
                {
                    line.Append(' ');
                }

                continue;
            }

            if (character == '\uFEFF' || char.IsControl(character))
            {
                continue;
            }

            if (char.IsHighSurrogate(character) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                line.Append(character).Append(text[++i]);
                continue;
            }

            line.Append(char.IsSurrogate(character) ? '\uFFFD' : character);
        }
    }

    private static string Cut(string title)
    {
        if (title.Length <= MaxTitleLength)
        {
            return title;
        }

        return title[..(char.IsHighSurrogate(title[MaxTitleLength - 1]) ? MaxTitleLength - 1 : MaxTitleLength)];
    }

    private static bool IsNoFollow(string? rel)
    {
        return rel != null && rel
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Contains("nofollow", StringComparer.OrdinalIgnoreCase);
    }

    // "beacondocs: noindex" is for Beacon, "otherbot: noindex" is not; "unavailable_after: ..." names no crawler.
    private static string HeaderDirectives(string header)
    {
        var colon = header.IndexOf(':');
        var agent = colon < 0 ? string.Empty : header[..colon].Trim();
        if (agent.Length == 0 || agent.Contains(',') || agent.Equals("unavailable_after", StringComparison.OrdinalIgnoreCase))
        {
            return header;
        }

        return agent.Equals(WebsiteRobots.ProductToken, StringComparison.OrdinalIgnoreCase) ? header[(colon + 1)..] : string.Empty;
    }

    // Every link of the page is resolved against it, so a long one would be repeated in each of them.
    private static Uri? BaseOf(Uri address, string stated)
    {
        return stated.Length <= WebsiteAddress.MaxLength && Uri.TryCreate(address, stated, out var uri) ? uri : null;
    }

    // Each address once and in the page's order, at most one more than are kept, which says that there are more.
    private static List<string> Resolved(List<string> links, Uri baseAddress)
    {
        var resolved = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var link in links)
        {
            if (resolved.Count > MaxLinks)
            {
                break;
            }

            if (link.Length is > 0 and <= WebsiteAddress.MaxLength
                && link[0] != '#'
                && Uri.TryCreate(baseAddress, link, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
                && uri.AbsoluteUri is { Length: <= WebsiteAddress.MaxLength } address
                && seen.Add(address))
            {
                resolved.Add(address);
            }
        }

        return resolved;
    }

    // A byte order mark, then the answer's charset, then the one the page states near its start, then UTF-8.
    private static string Decode(byte[] body, string? charset)
    {
        var encoding = EncodingOf(charset) ?? EncodingOf(StatedCharset(body)) ?? Encoding.UTF8;
        using var reader = new StreamReader(new MemoryStream(body, false), encoding, true);

        return reader.ReadToEnd();
    }

    private static string? StatedCharset(byte[] body)
    {
        var start = Encoding.Latin1.GetString(body, 0, Math.Min(body.Length, 2048));
        var at = start.IndexOf("charset=", StringComparison.OrdinalIgnoreCase);
        if (at < 0)
        {
            return null;
        }

        var name = start[(at + "charset=".Length)..]
            .TrimStart('"', '\'', ' ')
            .TakeWhile(x => char.IsAsciiLetterOrDigit(x) || x is '-' or '_' or ':')
            .ToArray();

        return new string(name);
    }

    private static Encoding? EncodingOf(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Equals("utf-7", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        try
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(name) ?? Encoding.GetEncoding(name);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}

/// <summary>Writes the content of a page's tokens as Markdown, block by block.</summary>
internal sealed class WebsitePageWriter(List<HtmlToken> tokens)
{
    private const int MaxListDepth = 6;

    /// <summary>The most Markdown one page may become: its form (indents, escapes) can take more than its text.</summary>
    internal const int MaxLength = 16 * 1024 * 1024;

    private const int MaxNumber = 999_999_999;

    // Never the page's own words: code, controls, and what surrounds the content on every page of a site.
    private static readonly HashSet<string> Dropped =
    [
        "head", "title", "script", "style", "noscript", "template", "svg", "math", "canvas", "iframe", "object", "audio", "video", "noembed",
        "noframes", "nav", "footer", "button", "select", "textarea", "datalist", "dialog", "menu"
    ];

    private static readonly HashSet<string> DroppedRoles =
        ["navigation", "banner", "contentinfo", "search", "complementary", "menu", "menubar", "dialog", "alertdialog", "toolbar"];

    private static readonly HashSet<string> Blocks =
    [
        "address", "article", "aside", "blockquote", "body", "center", "dd", "details", "div", "dl", "dt", "fieldset", "figcaption", "figure", "form",
        "h1", "h2", "h3", "h4", "h5", "h6", "header", "hr", "html", "legend", "li", "main", "ol", "p", "pre", "section", "summary", "table",
        "caption", "tbody", "td", "tfoot", "th", "thead", "tr", "ul"
    ];

    private readonly StringBuilder _output = new();

    private readonly StringBuilder _text = new();

    private readonly List<ListLevel> _lists = [];

    private string _title = string.Empty;

    private int _heading;

    private bool _lastWasItem;

    /// <summary>The content's first first-level heading (empty without one) and the content.</summary>
    public (string Title, string Markdown) Write()
    {
        var (start, end) = Content();
        var isOwnPart = start > 0;
        for (var i = start; i < end; i++)
        {
            var token = tokens[i];
            if (token.Kind == HtmlTokenKind.Text)
            {
                WebsitePageText.AppendTo(_text, token.Text);
                continue;
            }

            if (token.Kind == HtmlTokenKind.End)
            {
                CloseTag(token.Name);
                continue;
            }

            if (token.End > i && IsDropped(token, isOwnPart))
            {
                if (Blocks.Contains(token.Name) || token.Name is "nav" or "footer")
                {
                    Flush();
                }

                i = token.End;
                continue;
            }

            if (token.Name == "pre" && token.End > i)
            {
                Flush();
                WritePreformatted(i + 1, token.End);
                i = token.End;
                continue;
            }

            if (token.Name == "table" && token.End > i && IsData(i))
            {
                Flush();
                WriteTable(i + 1, token.End);
                i = token.End;
                continue;
            }

            OpenTag(token);
        }

        Flush();

        return (_title, _output.ToString().Trim('\n'));
    }

    // The main element, else the page's one article, else everything.
    private (int Start, int End) Content()
    {
        var article = -1;
        var articles = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Kind != HtmlTokenKind.Start)
            {
                continue;
            }

            if (token.End > i && (token.Name == "main" || Is(token.Attribute("role"), "main")) && !IsHidden(token))
            {
                return (i + 1, token.End);
            }

            if (token.End > i && token.Name == "article")
            {
                articles++;
                article = i;
                i = token.End;
            }
        }

        return articles == 1 ? (article + 1, tokens[article].End) : (0, tokens.Count);
    }

    // A page's own header is its banner and its aside a sidebar; inside its main or article part a header introduces the
    // content and an aside is often a note.
    private static bool IsDropped(HtmlToken token, bool isOwnPart)
    {
        return Dropped.Contains(token.Name)
            || (token.Name is "header" or "aside" && !isOwnPart)
            || (token.Attribute("role") is { } role && DroppedRoles.Contains(role.Trim().ToLowerInvariant()))
            || IsHidden(token);
    }

    // A page that a script shows once it has loaded hides its whole body; that says nothing about its text.
    private static bool IsHidden(HtmlToken token)
    {
        if (token.Name is "html" or "body")
        {
            return false;
        }

        return token.Attribute("hidden") != null
            || Is(token.Attribute("aria-hidden"), "true")
            || token.Attribute("style")?.Replace(" ", string.Empty).Contains("display:none", StringComparison.OrdinalIgnoreCase) == true;
    }

    private static bool Is(string? value, string expected) => value?.Trim().Equals(expected, StringComparison.OrdinalIgnoreCase) == true;

    private void OpenTag(HtmlToken token)
    {
        if (token.Name == "br")
        {
            BreakLine();
            return;
        }

        if (!Blocks.Contains(token.Name))
        {
            return;
        }

        Flush();
        switch (token.Name)
        {
            case "ul" or "ol":
                _lists.Add(new ListLevel(token.Name == "ol"));
                break;
            case "li" when _lists.Count > 0:
                _lists[^1].Number = Math.Min(_lists[^1].Number + 1, MaxNumber);
                _lists[^1].IsMarkerDue = true;
                break;
            case ['h', >= '1' and <= '6']:
                _heading = token.Name[1] - '0';
                break;
        }
    }

    private void CloseTag(string name)
    {
        if (!Blocks.Contains(name))
        {
            return;
        }

        Flush();
        switch (name)
        {
            case "ul" or "ol" when _lists.Count > 0:
                _lists.RemoveAt(_lists.Count - 1);
                break;
            case "li" when _lists.Count > 0:
                _lists[^1].IsMarkerDue = false;
                break;
            case ['h', >= '1' and <= '6']:
                _heading = 0;
                break;
        }
    }

    private void BreakLine()
    {
        if (_heading > 0 || _lists.Count > 0)
        {
            WebsitePageText.AppendTo(_text, " ");
            return;
        }

        while (_text.Length > 0 && _text[^1] == ' ')
        {
            _text.Length--;
        }

        if (_text.Length > 0)
        {
            _text.Append('\n');
        }
    }

    // Ends the block whose text was gathered: a heading, a list item (or a further paragraph of one), or a paragraph.
    private void Flush()
    {
        var text = _text.ToString().Trim();
        _text.Clear();
        if (text.Length == 0)
        {
            return;
        }

        if (_heading > 0)
        {
            var heading = text.TrimEnd(' ', '¶');
            if (heading.Length == 0)
            {
                return;
            }

            if (_heading == 1 && _title.Length == 0)
            {
                _title = heading;
            }

            // A heading in a list item is that item's text.
            if (_lists.Count == 0)
            {
                Append(new string('#', _heading) + " " + MarkdownText.Heading(heading), false);
                return;
            }

            text = heading;
        }

        if (_lists.Count == 0)
        {
            Append(MarkdownText.Paragraph(text), false);
            return;
        }

        var list = _lists[^1];
        var indent = Indent();
        if (list.IsMarkerDue)
        {
            list.IsMarkerDue = false;
            Append(indent + list.Marker + MarkdownText.Item(text), true);
            return;
        }

        Append(indent + new string(' ', list.Marker.Length) + MarkdownText.Paragraph(text), false);
    }

    // The space the markers of the lists around the innermost one take.
    private string Indent()
    {
        var width = _lists
            .Take(Math.Min(_lists.Count - 1, MaxListDepth))
            .Sum(x => x.Marker.Length);

        return new string(' ', width);
    }

    private void Append(string block, bool isItem)
    {
        EnsureFits(block.Length);
        if (_output.Length > 0)
        {
            _output.Append(isItem && _lastWasItem ? "\n" : "\n\n");
        }

        _output.Append(block);
        _lastWasItem = isItem;
    }

    private void EnsureFits(long length)
    {
        if (_output.Length + length > MaxLength)
        {
            throw WebsiteRequestException.Unreadable();
        }
    }

    private void WritePreformatted(int start, int end)
    {
        var code = new StringBuilder();
        for (var i = start; i < end; i++)
        {
            var token = tokens[i];
            if (token.Kind == HtmlTokenKind.Text)
            {
                code.Append(token.Text);
            }
            else if (token.Kind == HtmlTokenKind.Start && token.End > i && IsDropped(token, true))
            {
                i = token.End;
            }
            else if (token.Kind == HtmlTokenKind.Start && token.Name == "br")
            {
                code.Append('\n');
            }
        }

        var lines = code
            .ToString()
            .ReplaceLineEndings("\n")
            .Split('\n')
            .Select(PreformattedLine)
            .ToList();
        var text = string.Join('\n', lines).Trim('\n');
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        // Longer than any run of back quotes in the text, so nothing in it ends the block.
        var fence = new string('`', Math.Max(3, LongestRun(text) + 1));
        var indent = _lists.Count == 0 ? string.Empty : Indent() + new string(' ', _lists[^1].Marker.Length);
        var block = $"{fence}\n{text}\n{fence}";
        if (indent.Length == 0)
        {
            Append(block, false);
            return;
        }

        // Measured before it is built: many short lines take far more room indented.
        EnsureFits(text.Length + ((long)indent.Length * (lines.Count(x => x.Length > 0) + 2)));
        var indented = block
            .Split('\n')
            .Select(x => x.Length == 0 ? x : indent + x);
        Append(string.Join('\n', indented), false);
    }

    private static string PreformattedLine(string line)
    {
        var kept = new StringBuilder(line.Length);
        for (var i = 0; i < line.Length; i++)
        {
            var character = line[i];
            if (char.IsHighSurrogate(character) && i + 1 < line.Length && char.IsLowSurrogate(line[i + 1]))
            {
                kept.Append(character).Append(line[++i]);
            }
            else if (character == '\t' || !char.IsControl(character))
            {
                kept.Append(char.IsSurrogate(character) ? '\uFFFD' : character);
            }
        }

        return kept.ToString().TrimEnd();
    }

    private static int LongestRun(string text)
    {
        var longest = 0;
        var run = 0;
        foreach (var character in text)
        {
            run = character == '`' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        return longest;
    }

    // A table that holds a heading, another table or preformatted text lays out a page; its cells are read as blocks. The
    // scan ends at the first of them, so nested tables stay linear.
    private bool IsData(int start)
    {
        for (var i = start + 1; i < tokens[start].End; i++)
        {
            if (tokens[i].Kind == HtmlTokenKind.Start && tokens[i].Name is "table" or "pre" or ['h', >= '1' and <= '6'])
            {
                return false;
            }
        }

        return true;
    }

    private void WriteTable(int start, int end)
    {
        var rows = new List<List<string>>();
        var cell = new StringBuilder();
        var outside = new StringBuilder();
        var inCell = false;
        for (var i = start; i < end; i++)
        {
            var token = tokens[i];
            if (token.Kind == HtmlTokenKind.Text)
            {
                WebsitePageText.AppendTo(inCell ? cell : outside, token.Text);
                continue;
            }

            if (token.Kind == HtmlTokenKind.Start && token.End > i && IsDropped(token, true))
            {
                i = token.End;
                continue;
            }

            var isStart = token.Kind == HtmlTokenKind.Start;
            if (token.Name is "td" or "th" or "tr")
            {
                EndCell();
                if (isStart && token.Name == "tr")
                {
                    rows.Add([]);
                }
                else if (isStart)
                {
                    inCell = true;
                }
            }
            else if (token.Name == "br" || Blocks.Contains(token.Name))
            {
                WebsitePageText.AppendTo(inCell ? cell : outside, " ");
            }
        }

        EndCell();

        // The caption, or text the browser would move out of the table.
        var before = outside.ToString().Trim();
        if (before.Length > 0)
        {
            Append(MarkdownText.Paragraph(before), false);
        }

        var filled = rows
            .Where(x => x.Any(y => y.Length > 0))
            .ToList();
        if (filled.Count == 0)
        {
            return;
        }

        // A row with far fewer cells than the widest is not padded to its width: a reader fills it up itself.
        var width = filled[0].Count;
        var lines = new List<string>
        {
            RowOf(filled[0]),
            RowOf(Enumerable.Repeat("---", width))
        };
        lines.AddRange(filled
            .Skip(1)
            .Select(x => RowOf(x.Count <= width ? x : [.. x.Take(width - 1), string.Join(' ', x.Skip(width - 1))])));

        // A table cannot stand inside a list item without its indent.
        var indent = _lists.Count == 0 ? string.Empty : Indent() + new string(' ', _lists[^1].Marker.Length);
        Append(indent + string.Join("\n" + indent, lines), false);

        void EndCell()
        {
            if (inCell)
            {
                if (rows.Count == 0)
                {
                    rows.Add([]);
                }

                rows[^1].Add(MarkdownText.Cell(cell.ToString().Trim()));
            }

            cell.Clear();
            inCell = false;
        }
    }

    private static string RowOf(IEnumerable<string> cells) => "| " + string.Join(" | ", cells) + " |";

    private sealed class ListLevel(bool isOrdered)
    {
        public int Number { get; set; }

        public bool IsMarkerDue { get; set; }

        public string Marker => isOrdered ? Math.Max(Number, 1).ToString(CultureInfo.InvariantCulture) + ". " : "- ";
    }
}
