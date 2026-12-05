using System.Globalization;
using System.Net;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Beacon.Core.KnowledgeSources;

/// <summary>
/// Markdown converted from a page's storage format; <see cref="IsPlainTextFallback"/> when the markup could not be parsed or
/// was too long, or part of it nested too deep was kept as plain text.
/// </summary>
internal sealed record ConfluenceMarkdown(string Text, bool IsPlainTextFallback);

/// <summary>
/// Turns a Confluence page's storage format (XHTML with <c>ac:</c> and <c>ri:</c> elements) into Markdown: headings,
/// paragraphs, emphasis, links, lists (nested, ordered, tasks), tables (first row as header), code and noformat macros as
/// fenced blocks, info/note/warning/tip panels as labelled block quotes, inline code and line breaks. Any other macro keeps
/// only its body text (never its parameters); user mentions, attachments and emoticons are dropped and images reduced to
/// their alt text. The markup is parsed as XML with DTDs prohibited and no resolver, after named HTML entities are
/// rewritten as character references, so no entity is ever expanded from the input. Markup the XML parser refuses and input
/// over <see cref="MaxInputLength"/> characters fall back to the stripped text, and nesting deeper than
/// <see cref="MaxDepth"/> keeps that part as plain text; each is reported as <see cref="ConfluenceMarkdown.IsPlainTextFallback"/>.
/// Only parser failures are caught: a rendering failure is a bug and throws. Uses no regular expressions.
/// </summary>
internal static class ConfluenceStorageConverter
{
    /// <summary>The longest storage body converted as markup; a longer one keeps the stripped text of its start.</summary>
    internal const int MaxInputLength = 4_000_000;

    /// <summary>The deepest nesting rendered as Markdown; deeper content is kept as plain text.</summary>
    internal const int MaxDepth = 32;

    private const string ContentNamespace = "http://atlassian.com/content";

    private const string ResourceNamespace = "http://atlassian.com/resource/identifier";

    private const string TemplateNamespace = "http://atlassian.com/template";

    private static readonly XNamespace Ac = ContentNamespace;

    private static readonly XNamespace Ri = ResourceNamespace;

    private static readonly HashSet<string> HtmlBlocks = new(StringComparer.Ordinal)
    {
        "p", "h1", "h2", "h3", "h4", "h5", "h6", "ul", "ol", "table", "pre", "blockquote", "hr", "div", "section",
        "article", "header", "footer", "main", "aside", "nav", "figure", "figcaption", "details", "summary", "center",
        "dl", "dt", "dd", "li",
    };

    private static readonly HashSet<string> AcBlocks = new(StringComparer.Ordinal)
    {
        "layout", "layout-section", "layout-cell", "task-list", "rich-text-body", "adf-extension", "adf-node",
        "adf-content", "adf-fallback",
    };

    // Set while one conversion (synchronous, on one thread) renders content below MaxDepth as plain text.
    [ThreadStatic]
    private static bool _depthLimitReached;

    private static readonly Dictionary<string, string> PanelLabels = new(StringComparer.Ordinal)
    {
        ["info"] = "Info",
        ["note"] = "Note",
        ["warning"] = "Warning",
        ["tip"] = "Tip",
        ["panel"] = "Panel",
        ["success"] = "Success",
        ["error"] = "Error",
    };

    public static string ToMarkdown(string? storage)
    {
        return Convert(storage).Text;
    }

    public static ConfluenceMarkdown Convert(string? storage)
    {
        if (string.IsNullOrWhiteSpace(storage))
        {
            return new ConfluenceMarkdown(string.Empty, false);
        }

        if (storage.Length > MaxInputLength)
        {
            return new ConfluenceMarkdown(StrippedText(storage[..MaxInputLength]), true);
        }

        XElement root;
        try
        {
            root = Parse(storage);
        }
        catch (XmlException)
        {
            // Markup the parser cannot take keeps its text: never a failed page. A renderer failure is a bug and throws.
            return new ConfluenceMarkdown(StrippedText(storage), true);
        }

        _depthLimitReached = false;
        var text = Blocks(root, 0, "\n\n").Trim();

        return new ConfluenceMarkdown(text, _depthLimitReached);
    }

    /// <summary>
    /// The text of markup with every tag, comment, declaration (a DTD's internal subset included) and processing
    /// instruction removed, CDATA kept as written, HTML character references decoded (no entity is defined from the
    /// input), control characters dropped and whitespace collapsed.
    /// </summary>
    internal static string StrippedText(string markup)
    {
        var text = new StringBuilder(markup.Length);
        var i = 0;
        while (i < markup.Length)
        {
            var c = markup[i];
            if (c != '<')
            {
                text.Append(c);
                i++;
                continue;
            }

            if (StartsAt(markup, i, "<![CDATA["))
            {
                var end = markup.IndexOf("]]>", i + 9, StringComparison.Ordinal);
                var stop = end < 0 ? markup.Length : end;
                text.Append(markup, i + 9, stop - i - 9);
                i = end < 0 ? markup.Length : end + 3;
                continue;
            }

            if (StartsAt(markup, i, "<!--"))
            {
                i = Skip(markup, i + 4, "-->");
                continue;
            }

            if (StartsAt(markup, i, "<!"))
            {
                var close = markup.IndexOf('>', i + 2);
                var subset = markup.IndexOf('[', i + 2);
                i = subset >= 0 && (close < 0 || subset < close) ? Skip(markup, subset, "]>") : Skip(markup, i + 2, ">");
                continue;
            }

            if (StartsAt(markup, i, "<?"))
            {
                i = Skip(markup, i + 2, "?>");
                continue;
            }

            var next = i + 1 < markup.Length ? markup[i + 1] : ' ';
            if (!char.IsAsciiLetter(next) && next != '/')
            {
                // A '<' that opens no tag is text.
                text.Append(c);
                i++;
                continue;
            }

            var tagEnd = markup.IndexOf('>', i + 1);
            if (tagEnd < 0)
            {
                break;
            }

            text.Append(IsLineBreakingTag(markup, i + 1, tagEnd) ? '\n' : ' ');
            i = tagEnd + 1;
        }

        var decoded = WebUtility.HtmlDecode(text.ToString());
        var clean = new StringBuilder(decoded.Length);
        foreach (var x in decoded)
        {
            if (x == '\n')
            {
                clean.Append('\n');
            }
            else if (char.IsWhiteSpace(x))
            {
                clean.Append(' ');
            }
            else if (!char.IsControl(x))
            {
                clean.Append(x);
            }
        }

        return CollapseInline(clean.ToString());
    }

    /// <summary>
    /// The storage text with named HTML entities rewritten as character references (the five XML entities kept), stray
    /// ampersands escaped, invalid character references replaced and characters XML does not allow dropped; CDATA
    /// sections and comments copied unchanged.
    /// </summary>
    internal static string ReplaceNamedEntities(string storage)
    {
        var text = new StringBuilder(storage.Length + 64);
        var i = 0;
        while (i < storage.Length)
        {
            var c = storage[i];
            if (c == '<' && StartsAt(storage, i, "<![CDATA["))
            {
                i = CopyThrough(storage, i, "]]>", text);
                continue;
            }

            if (c == '<' && StartsAt(storage, i, "<!--"))
            {
                i = CopyThrough(storage, i, "-->", text);
                continue;
            }

            if (c == '&')
            {
                i = AppendReference(storage, i, text);
                continue;
            }

            if (char.IsHighSurrogate(c) && i + 1 < storage.Length && char.IsLowSurrogate(storage[i + 1]))
            {
                text.Append(c).Append(storage[i + 1]);
                i += 2;
                continue;
            }

            if (XmlConvert.IsXmlChar(c))
            {
                text.Append(c);
            }

            i++;
        }

        return text.ToString();
    }

    // Content below MaxDepth kept as plain text: the conversion reports it as a plain-text fallback.
    private static string Flattened(string text)
    {
        _depthLimitReached = true;

        return text;
    }

    private static XElement Parse(string storage)
    {
        var xml = $"<root xmlns:ac=\"{ContentNamespace}\" xmlns:ri=\"{ResourceNamespace}\" xmlns:at=\"{TemplateNamespace}\">{ReplaceNamedEntities(storage)}</root>";
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            MaxCharactersInDocument = (long)MaxInputLength * 4,
            CloseInput = true,
        };

        using var reader = XmlReader.Create(new StringReader(xml), settings);

        return XElement.Load(reader, LoadOptions.PreserveWhitespace);
    }

    // The children of a container as Markdown blocks: runs of inline content become paragraphs.
    private static string Blocks(XElement container, int depth, string separator)
    {
        if (depth > MaxDepth)
        {
            return Flattened(CollapseInline(Spaced(PlainText(container))));
        }

        var blocks = new List<string>();
        var inline = new StringBuilder();
        foreach (var node in container.Nodes())
        {
            if (node is XElement element && IsBlock(element))
            {
                Flush(inline, blocks);
                var block = Block(element, depth + 1).Trim('\n');
                if (!string.IsNullOrWhiteSpace(block))
                {
                    blocks.Add(block);
                }
            }
            else
            {
                inline.Append(Inline(node, depth + 1));
            }
        }

        Flush(inline, blocks);

        return string.Join(separator, blocks);
    }

    private static string Block(XElement element, int depth)
    {
        if (depth > MaxDepth)
        {
            return Flattened(CollapseInline(Spaced(PlainText(element))));
        }

        if (element.Name.Namespace == Ac)
        {
            return element.Name.LocalName switch
            {
                "structured-macro" or "macro" => Macro(element, depth, block: true),
                "task-list" => TaskList(element, depth),
                "adf-node" => AdfNode(element, depth),
                "adf-fallback" => element.Parent?.Elements(Ac + "adf-node").Any() == true ? string.Empty : Blocks(element, depth, "\n\n"),
                _ => Blocks(element, depth, "\n\n"),
            };
        }

        var name = HtmlName(element);
        return name switch
        {
            "h1" or "h2" or "h3" or "h4" or "h5" or "h6" => Heading(element, name[1] - '0', depth),
            "ul" => List(element, ordered: false, depth),
            "ol" => List(element, ordered: true, depth),
            "table" => Table(element, depth),
            "pre" => Fence(null, PlainText(element)),
            "blockquote" => Quote(null, Blocks(element, depth, "\n\n")),
            "hr" => "---",
            _ => Blocks(element, depth, "\n\n"),
        };
    }

    private static string Inline(XNode node, int depth)
    {
        if (node is XText text)
        {
            return Spaced(text.Value);
        }

        if (node is not XElement element)
        {
            return string.Empty;
        }

        if (depth > MaxDepth)
        {
            return Flattened(Spaced(PlainText(element)));
        }

        if (element.Name.Namespace == Ri)
        {
            return string.Empty;
        }

        if (element.Name.Namespace == Ac)
        {
            return element.Name.LocalName switch
            {
                "link" => AcLink(element, depth),
                "image" => Spaced(AttributeOf(element, Ac + "alt") ?? string.Empty),
                "structured-macro" or "macro" => Macro(element, depth, block: false),
                "plain-text-body" or "plain-text-link-body" => Spaced(PlainText(element)),
                "emoticon" or "placeholder" or "parameter" or "adf-attribute" or "task-id" or "task-status" => string.Empty,
                _ => InlineChildren(element, depth),
            };
        }

        return HtmlName(element) switch
        {
            "strong" or "b" => Wrap(InlineChildren(element, depth), "**"),
            "em" or "i" => Wrap(InlineChildren(element, depth), "*"),
            "s" or "del" or "strike" => Wrap(InlineChildren(element, depth), "~~"),
            "code" or "tt" or "kbd" or "samp" => InlineCode(PlainText(element)),
            "a" => Anchor(element, depth),
            "br" => "\n",
            "img" => Spaced(element.Attribute("alt")?.Value ?? string.Empty),
            "time" => Spaced(element.Attribute("datetime")?.Value ?? PlainText(element)),
            "script" or "style" => string.Empty,
            _ => InlineChildren(element, depth),
        };
    }

    private static string InlineChildren(XElement element, int depth)
    {
        var text = new StringBuilder();
        foreach (var node in element.Nodes())
        {
            text.Append(Inline(node, depth + 1));
        }

        return text.ToString();
    }

    private static string Heading(XElement element, int level, int depth)
    {
        var title = CollapseInline(InlineChildren(element, depth)).Replace('\n', ' ');

        return title.Length == 0 ? string.Empty : $"{new string('#', level)} {title}";
    }

    private static string List(XElement list, bool ordered, int depth)
    {
        var lines = new List<string>();
        var number = int.TryParse(list.Attribute("start")?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var start) ? start : 1;
        var previousMarkerWidth = 2;
        foreach (var item in list.Elements())
        {
            var name = HtmlName(item);
            if (name is "ul" or "ol")
            {
                // A list written straight inside a list belongs to the item before it.
                var nested = Block(item, depth + 1);
                if (nested.Length > 0)
                {
                    lines.Add(Indent(new string(' ', previousMarkerWidth), nested));
                }

                continue;
            }

            var marker = ordered ? $"{number++}. " : "- ";
            previousMarkerWidth = marker.Length;
            lines.Add(Indent(marker, Blocks(item, depth + 1, "\n")));
        }

        return string.Join("\n", lines);
    }

    private static string TaskList(XElement list, int depth)
    {
        var lines = new List<string>();
        foreach (var task in list.Elements(Ac + "task"))
        {
            var done = string.Equals(task.Element(Ac + "task-status")?.Value.Trim(), "complete", StringComparison.OrdinalIgnoreCase);
            var body = task.Element(Ac + "task-body");
            var text = body == null ? string.Empty : Blocks(body, depth + 1, "\n");
            lines.Add(Indent(done ? "- [x] " : "- [ ] ", text));
        }

        return string.Join("\n", lines);
    }

    private static string Table(XElement table, int depth)
    {
        var rows = RowsOf(table)
            .Select(x => x
                .Elements()
                .Where(y => HtmlName(y) is "th" or "td")
                .Select(y => Cell(y, depth))
                .ToList())
            .ToList();

        var columns = rows.Count == 0 ? 0 : rows.Max(x => x.Count);
        if (columns == 0)
        {
            return string.Empty;
        }

        var lines = new List<string>
        {
            Row(rows[0], columns),
            Row(Enumerable.Repeat("---", columns).ToList(), columns),
        };
        lines.AddRange(rows
            .Skip(1)
            .Select(x => Row(x, columns)));

        return string.Join("\n", lines);
    }

    // The table's rows, directly or in its head, body and foot, in document order.
    private static IEnumerable<XElement> RowsOf(XElement table)
    {
        foreach (var child in table.Elements())
        {
            var name = HtmlName(child);
            if (name == "tr")
            {
                yield return child;
            }
            else if (name is "thead" or "tbody" or "tfoot")
            {
                foreach (var row in child.Elements().Where(x => HtmlName(x) == "tr"))
                {
                    yield return row;
                }
            }
        }
    }

    private static string Cell(XElement cell, int depth)
    {
        return Blocks(cell, depth + 1, " ")
            .Replace('\n', ' ')
            .Replace("|", "\\|", StringComparison.Ordinal)
            .Trim();
    }

    private static string Row(List<string> cells, int columns)
    {
        var padded = cells
            .Concat(Enumerable.Repeat(string.Empty, columns - cells.Count))
            .Select(x => x.Length == 0 ? " " : $" {x} ");

        return $"|{string.Join("|", padded)}|";
    }

    private static string Macro(XElement macro, int depth, bool block)
    {
        var name = (AttributeOf(macro, Ac + "name") ?? string.Empty).Trim().ToLowerInvariant();
        if (name is "code" or "noformat")
        {
            var code = Fence(name == "code" ? Parameter(macro, "language") : null, PlainBody(macro));

            return block ? code : $"\n{code}\n";
        }

        if (PanelLabels.TryGetValue(name, out var label))
        {
            var body = macro.Element(Ac + "rich-text-body");

            return Quote(LabelOf(label, Parameter(macro, "title")), body == null ? string.Empty : Blocks(body, depth, "\n\n"));
        }

        if (name == "status")
        {
            var title = Parameter(macro, "title");

            return string.IsNullOrWhiteSpace(title) ? string.Empty : $"[{CollapseInline(Spaced(title))}]";
        }

        var rich = macro.Element(Ac + "rich-text-body");
        if (rich != null)
        {
            return block ? Blocks(rich, depth, "\n\n") : InlineChildren(rich, depth);
        }

        var plain = macro.Element(Ac + "plain-text-body");

        return plain == null ? string.Empty : Spaced(PlainText(plain));
    }

    private static string AdfNode(XElement node, int depth)
    {
        var content = node.Elements(Ac + "adf-content").ToList();
        var body = string.Join("\n\n", content
            .Select(x => Blocks(x, depth, "\n\n"))
            .Concat(node
                .Elements(Ac + "adf-node")
                .Select(x => AdfNode(x, depth + 1)))
            .Where(x => x.Length > 0));

        if (node.Attribute("type")?.Value != "panel")
        {
            return body;
        }

        var panelType = node
            .Elements(Ac + "adf-attribute")
            .Where(x => x.Attribute("key")?.Value == "panel-type")
            .Select(x => x.Value.Trim().ToLowerInvariant())
            .FirstOrDefault();

        return Quote(PanelLabels.GetValueOrDefault(panelType ?? string.Empty, "Panel"), body);
    }

    private static string AcLink(XElement link, int depth)
    {
        if (link.Element(Ri + "user") != null)
        {
            return string.Empty;
        }

        var plain = link.Element(Ac + "plain-text-link-body");
        var rich = link.Element(Ac + "link-body");
        var text = plain != null
            ? CollapseInline(Spaced(PlainText(plain)))
            : rich != null ? CollapseInline(InlineChildren(rich, depth)) : string.Empty;

        if (text.Length == 0)
        {
            var target = link.Element(Ri + "page") ?? link.Element(Ri + "blog-post");
            text = CollapseInline(Spaced(AttributeOf(target, Ri + "content-title") ?? string.Empty));
        }

        var url = SafeUrl(AttributeOf(link.Element(Ri + "url"), Ri + "value"));
        if (url != null)
        {
            return MarkdownLink(text.Length == 0 ? url : text, url);
        }

        return text;
    }

    private static string Anchor(XElement anchor, int depth)
    {
        var text = CollapseInline(InlineChildren(anchor, depth)).Replace('\n', ' ');
        var url = SafeUrl(anchor.Attribute("href")?.Value);
        if (url == null)
        {
            return text;
        }

        return MarkdownLink(text.Length == 0 ? url : text, url);
    }

    private static string MarkdownLink(string text, string url)
    {
        var label = text
            .Replace("[", "\\[", StringComparison.Ordinal)
            .Replace("]", "\\]", StringComparison.Ordinal);
        var target = url
            .Replace(" ", "%20", StringComparison.Ordinal)
            .Replace("(", "%28", StringComparison.Ordinal)
            .Replace(")", "%29", StringComparison.Ordinal);

        return $"[{label}]({target})";
    }

    // Only absolute http, https and mailto links are kept as links; anything else keeps its text.
    private static string? SafeUrl(string? href)
    {
        var value = href?.Trim();

        return !string.IsNullOrEmpty(value)
            && Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeMailto)
                ? uri.AbsoluteUri
                : null;
    }

    private static string Fence(string? language, string code)
    {
        var body = code
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Trim('\n');
        var fence = new string('`', Math.Max(3, LongestRun(body, '`') + 1));
        var tag = language?.Trim() is { Length: > 0 and <= 32 } value
            && value.All(x => char.IsAsciiLetterOrDigit(x) || x is '_' or '+' or '#' or '.' or '-')
                ? value.ToLowerInvariant()
                : string.Empty;

        return $"{fence}{tag}\n{body}\n{fence}";
    }

    private static string InlineCode(string code)
    {
        var text = CollapseInline(Spaced(code)).Replace('\n', ' ');
        if (text.Length == 0)
        {
            return string.Empty;
        }

        var ticks = new string('`', LongestRun(text, '`') + 1);
        var pad = text.StartsWith('`') || text.EndsWith('`') ? " " : string.Empty;

        return $"{ticks}{pad}{text}{pad}{ticks}";
    }

    private static string Wrap(string inner, string marker)
    {
        var trimmed = inner.Trim(' ', '\n');
        if (trimmed.Length == 0)
        {
            return inner;
        }

        var lead = inner.Length > 0 && inner[0] is ' ' or '\n' ? " " : string.Empty;
        var trail = inner.Length > 0 && inner[^1] is ' ' or '\n' ? " " : string.Empty;

        return $"{lead}{marker}{trimmed}{marker}{trail}";
    }

    private static string Quote(string? label, string body)
    {
        var lines = new List<string>();
        if (label != null)
        {
            lines.Add($"**{label}**");
            if (body.Length > 0)
            {
                lines.Add(string.Empty);
            }
        }

        if (body.Length > 0)
        {
            lines.AddRange(body.Split('\n'));
        }

        return string.Join("\n", lines.Select(x => x.Length == 0 ? ">" : $"> {x}"));
    }

    private static string LabelOf(string label, string? title)
    {
        var heading = CollapseInline(Spaced(title ?? string.Empty)).Replace('\n', ' ');

        return heading.Length == 0 ? label : $"{label}: {heading}";
    }

    // The first line after the marker, the rest indented to line up under it.
    private static string Indent(string marker, string content)
    {
        var lines = content.Split('\n');
        var indent = new string(' ', marker.Length);
        var text = new StringBuilder(marker.TrimEnd());
        for (var i = 0; i < lines.Length; i++)
        {
            if (i == 0)
            {
                if (lines[0].Length > 0)
                {
                    text.Append(' ').Append(lines[0]);
                }

                continue;
            }

            text.Append('\n');
            if (lines[i].Length > 0)
            {
                text.Append(indent).Append(lines[i]);
            }
        }

        return text.ToString();
    }

    private static string? Parameter(XElement macro, string name)
    {
        return macro
            .Elements(Ac + "parameter")
            .Where(x => AttributeOf(x, Ac + "name") == name)
            .Select(x => PlainText(x))
            .FirstOrDefault();
    }

    private static string PlainBody(XElement macro)
    {
        var body = macro.Element(Ac + "plain-text-body") ?? macro.Element(Ac + "rich-text-body");

        return body == null ? string.Empty : PlainText(body);
    }

    // Text of every descendant, read without recursion.
    private static string PlainText(XElement element)
    {
        return string.Concat(element
            .DescendantNodes()
            .OfType<XText>()
            .Select(x => x.Value));
    }

    private static string? AttributeOf(XElement? element, XName name)
    {
        return element?.Attribute(name)?.Value;
    }

    private static string HtmlName(XElement element)
    {
        var space = element.Name.NamespaceName;

        return space is ContentNamespace or ResourceNamespace or TemplateNamespace
            ? string.Empty
            : element.Name.LocalName.ToLowerInvariant();
    }

    private static bool IsBlock(XElement element)
    {
        if (element.Name.Namespace == Ac)
        {
            var name = element.Name.LocalName;

            return AcBlocks.Contains(name) || (name is "structured-macro" or "macro" && IsBlockMacro(element));
        }

        return HtmlBlocks.Contains(HtmlName(element));
    }

    private static bool IsBlockMacro(XElement macro)
    {
        var name = (AttributeOf(macro, Ac + "name") ?? string.Empty).Trim().ToLowerInvariant();

        return name is "code" or "noformat"
            || PanelLabels.ContainsKey(name)
            || macro.Element(Ac + "rich-text-body") != null;
    }

    private static void Flush(StringBuilder inline, List<string> blocks)
    {
        var text = CollapseInline(inline.ToString());
        if (text.Length > 0)
        {
            blocks.Add(text);
        }

        inline.Clear();
    }

    // Every whitespace character as a plain space: line breaks come only from <br>.
    private static string Spaced(string text)
    {
        var spaced = new StringBuilder(text.Length);
        foreach (var x in text)
        {
            spaced.Append(char.IsWhiteSpace(x) ? ' ' : x);
        }

        return spaced.ToString();
    }

    // Runs of spaces become one, spaces next to a line break go, at most two line breaks in a row, both ends trimmed.
    private static string CollapseInline(string text)
    {
        var collapsed = new StringBuilder(text.Length);
        var space = false;
        var breaks = 0;
        foreach (var x in text)
        {
            if (x == '\n')
            {
                breaks++;
                space = false;
                continue;
            }

            if (x == ' ')
            {
                space = breaks == 0;
                continue;
            }

            if (collapsed.Length > 0 && breaks > 0)
            {
                collapsed.Append('\n', Math.Min(breaks, 2));
            }
            else if (collapsed.Length > 0 && space)
            {
                collapsed.Append(' ');
            }

            breaks = 0;
            space = false;
            collapsed.Append(x);
        }

        return collapsed.ToString();
    }

    private static int LongestRun(string text, char character)
    {
        var longest = 0;
        var run = 0;
        foreach (var x in text)
        {
            run = x == character ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        return longest;
    }

    // Rewrites one '&' at text[index]: a valid reference kept (named ones as character references), anything else escaped.
    private static int AppendReference(string text, int index, StringBuilder output)
    {
        var end = text.IndexOf(';', index + 1, Math.Min(34, text.Length - index - 1));
        if (end < 0)
        {
            output.Append("&amp;");

            return index + 1;
        }

        var name = text.Substring(index + 1, end - index - 1);
        if (name.Length > 1 && name[0] == '#')
        {
            output.Append(CharacterReference(name) ?? "&#xFFFD;");

            return end + 1;
        }

        if (name.Length == 0 || !char.IsAsciiLetter(name[0]) || !name.All(char.IsAsciiLetterOrDigit))
        {
            output.Append("&amp;");

            return index + 1;
        }

        if (name is "amp" or "lt" or "gt" or "quot" or "apos")
        {
            output.Append('&').Append(name).Append(';');

            return end + 1;
        }

        var reference = $"&{name};";
        var decoded = WebUtility.HtmlDecode(reference);
        if (decoded == reference)
        {
            // Not an HTML entity: kept as the text it is.
            output.Append("&amp;").Append(name).Append(';');

            return end + 1;
        }

        foreach (var rune in decoded.EnumerateRunes())
        {
            output.Append("&#x").Append(rune.Value.ToString("X", CultureInfo.InvariantCulture)).Append(';');
        }

        return end + 1;
    }

    // "#123" or "#x1F" as a reference XML accepts, or null when it names no character XML allows.
    private static string? CharacterReference(string name)
    {
        var hex = name.Length > 2 && name[1] is 'x' or 'X';
        var digits = hex ? name[2..] : name[1..];
        if (digits.Length is 0 or > 8)
        {
            return null;
        }

        var parsed = hex
            ? int.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value)
            : int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out value);
        if (!parsed || !Rune.IsValid(value))
        {
            return null;
        }

        var allowed = value is 0x9 or 0xA or 0xD
            || value is >= 0x20 and <= 0xD7FF
            || value is >= 0xE000 and <= 0xFFFD
            || value is >= 0x10000 and <= 0x10FFFF;

        return allowed ? $"&#x{value.ToString("X", CultureInfo.InvariantCulture)};" : null;
    }

    private static int CopyThrough(string text, int index, string terminator, StringBuilder output)
    {
        var end = text.IndexOf(terminator, index, StringComparison.Ordinal);
        var stop = end < 0 ? text.Length : end + terminator.Length;
        output.Append(text, index, stop - index);

        return stop;
    }

    private static int Skip(string text, int index, string terminator)
    {
        var end = text.IndexOf(terminator, index, StringComparison.Ordinal);

        return end < 0 ? text.Length : end + terminator.Length;
    }

    private static bool StartsAt(string text, int index, string value)
    {
        return string.CompareOrdinal(text, index, value, 0, value.Length) == 0;
    }

    private static bool IsLineBreakingTag(string markup, int start, int end)
    {
        var nameStart = markup[start] == '/' ? start + 1 : start;
        var nameEnd = nameStart;
        while (nameEnd < end && char.IsAsciiLetterOrDigit(markup[nameEnd]))
        {
            nameEnd++;
        }

        var name = markup[nameStart..nameEnd].ToLowerInvariant();

        return name is "p" or "br" or "div" or "li" or "tr" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "pre" or "blockquote";
    }
}
