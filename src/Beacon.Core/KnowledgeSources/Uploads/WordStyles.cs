using System.Globalization;
using System.Xml;

namespace Beacon.Core.KnowledgeSources.Uploads;

/// <summary>
/// What a Word document's styles and numbering say about a paragraph's place: its heading level, whether its text is hidden,
/// and the list it belongs to. Styles inherit (<c>basedOn</c>); every style of a loop inherits from all of it. Hiding fails closed: how Word combines the
/// levels is not read the same way everywhere, so text counts as hidden when the document defaults or any style that applies
/// to it, or that such a style is based on, turns hiding on, whatever a nearer one says.
/// </summary>
internal sealed class WordStyles
{
    private const int MaxInheritance = 20;

    private readonly Dictionary<string, Style> _styles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _listOfNumber = new(StringComparer.Ordinal);
    private readonly HashSet<(string List, int Level)> _bullets = [];
    private readonly Dictionary<string, bool> _hides = new(StringComparer.Ordinal);
    private readonly Dictionary<WordStyleType, string> _defaults = [];
    private bool _documentHides;
    private WordFonts _documentFonts;

    public static WordStyles Read(WordDocumentPackage package, CancellationToken cancellationToken)
    {
        var styles = new WordStyles();
        using (var reader = package.Styles(cancellationToken))
        {
            if (reader != null)
            {
                styles.ReadStyles(package, reader, cancellationToken);
            }
        }

        using (var reader = package.Numbering(cancellationToken))
        {
            if (reader != null)
            {
                styles.ReadNumbering(package, reader, cancellationToken);
            }
        }

        return styles;
    }

    /// <summary>
    /// 1 to 6 for a heading style, else null. Without a style, or with one the document does not define, the default
    /// paragraph style applies, here and for lists.
    /// </summary>
    public int? HeadingOf(string? styleId)
    {
        return Chain(styleId)
            .Select(x => x.Heading)
            .FirstOrDefault(x => x != null);
    }

    /// <summary>
    /// Whether the document defaults or the style hide text. Without a style, or with one the document does not define, the
    /// default style of <paramref name="type"/> applies.
    /// </summary>
    public bool Hides(string? styleId, WordStyleType type)
    {
        var id = Applied(styleId, type);

        return _documentHides || (id != null && ChainHides(id));
    }

    /// <summary>The fonts of a run that names none itself: its character style's, else its paragraph's, else the document's.</summary>
    public WordFonts FontsOf(string? characterStyleId, string? paragraphStyleId)
    {
        return Chain(characterStyleId, WordStyleType.Character)
            .Concat(Chain(paragraphStyleId))
            .Aggregate(default(WordFonts), (x, y) => x.Over(y.Fonts))
            .Over(_documentFonts);
    }

    public (string? Number, int Level) ListOf(string? styleId)
    {
        var style = Chain(styleId).FirstOrDefault(x => x.ListNumber != null);

        return (style?.ListNumber, style?.ListLevel ?? 0);
    }

    public bool IsBullet(string number, int level)
    {
        return _listOfNumber.TryGetValue(number, out var list) && _bullets.Contains((list, level));
    }

    /// <summary>An on/off property: on unless its value says otherwise.</summary>
    public static bool IsOn(XmlReader reader)
    {
        return Value(reader) is not ("0" or "false" or "off");
    }

    public static string? Value(XmlReader reader) => reader.GetAttribute("val", reader.NamespaceURI);

    public static int? Number(string? value)
    {
        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;
    }

    /// <summary>The heading level of an outline level (0 to 8; 9 is body text).</summary>
    public static int? HeadingOfOutline(int? outline) => outline is >= 0 and <= 8 ? Math.Min(outline.Value + 1, 6) : null;

    private void ReadStyles(WordDocumentPackage package, XmlReader reader, CancellationToken cancellationToken)
    {
        Style? style = null;
        var more = package.Read(reader, cancellationToken);
        while (more)
        {
            // What the formatting was before a tracked change says nothing about the text now.
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName is "rPrChange" or "pPrChange" or "tblPrChange" or "trPrChange" or "tcPrChange")
            {
                package.Skip(reader, cancellationToken);
                more = !reader.EOF;
                continue;
            }

            if (reader.NodeType == XmlNodeType.Element)
            {
                style = ReadStyleElement(reader, style);
            }

            more = package.Read(reader, cancellationToken);
        }
    }

    // One element of the styles part; answers the style that what follows belongs to.
    private Style? ReadStyleElement(XmlReader reader, Style? style)
    {
        if (reader.LocalName == "style")
        {
            style = new Style();
            if (reader.GetAttribute("styleId", reader.NamespaceURI) is { } id)
            {
                _styles.TryAdd(id, style);
                if (TypeOf(reader) is { } type && reader.GetAttribute("default", reader.NamespaceURI) is "1" or "true" or "on")
                {
                    _defaults[type] = id;
                }
            }

            return style;
        }

        if (style == null)
        {
            // Before the first style stand the document defaults.
            _documentHides |= reader.LocalName == "vanish" && IsOn(reader);
            _documentFonts = reader.LocalName == "rFonts" ? WordFonts.Read(reader) : _documentFonts;

            return style;
        }

        switch (reader.LocalName)
        {
            case "name":
                style.Heading ??= HeadingOfName(Value(reader));
                break;
            case "basedOn":
                style.BasedOn = Value(reader);
                break;
            case "outlineLvl":
                style.Heading = HeadingOfOutline(Number(Value(reader))) ?? style.Heading;
                break;
            case "vanish":
                style.Hides |= IsOn(reader);
                break;
            case "rFonts":
                style.Fonts = WordFonts.Read(reader);
                break;
            case "numId":
                style.ListNumber = Value(reader);
                break;
            case "ilvl":
                style.ListLevel = Number(Value(reader));
                break;
        }

        return style;
    }

    private void ReadNumbering(WordDocumentPackage package, XmlReader reader, CancellationToken cancellationToken)
    {
        string? list = null;
        string? number = null;
        var level = 0;
        while (package.Read(reader, cancellationToken))
        {
            if (reader.NodeType != XmlNodeType.Element)
            {
                continue;
            }

            switch (reader.LocalName)
            {
                case "abstractNum":
                    list = reader.GetAttribute("abstractNumId", reader.NamespaceURI);
                    number = null;
                    break;
                case "lvl":
                    level = Number(reader.GetAttribute("ilvl", reader.NamespaceURI)) ?? 0;
                    break;
                case "numFmt" when list != null && Value(reader) == "bullet":
                    _bullets.Add((list, level));
                    break;
                case "num":
                    number = reader.GetAttribute("numId", reader.NamespaceURI);
                    list = null;
                    break;
                case "abstractNumId" when number != null && Value(reader) is { } value:
                    _listOfNumber.TryAdd(number, value);
                    break;
            }
        }
    }

    private static int? HeadingOfName(string? name)
    {
        if (string.Equals(name, "title", StringComparison.OrdinalIgnoreCase))
        {
            return 1;
        }

        if (name == null || !name.StartsWith("heading ", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return Number(name["heading ".Length..]) is { } level and >= 1 ? Math.Min(level, 6) : null;
    }

    private static WordStyleType? TypeOf(XmlReader reader)
    {
        return reader.GetAttribute("type", reader.NamespaceURI) switch
        {
            "paragraph" => WordStyleType.Paragraph,
            "character" => WordStyleType.Character,
            "table" => WordStyleType.Table,
            _ => null
        };
    }

    // The whole chain, however long: a style past a limit could be the one that hides. Each style is looked at once.
    private bool ChainHides(string styleId)
    {
        var chain = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var hides = false;
        for (var id = styleId; id != null && _styles.TryGetValue(id, out var style); id = style.BasedOn)
        {
            if (_hides.TryGetValue(id, out var known))
            {
                hides |= known;
                break;
            }

            if (!seen.Add(id))
            {
                // A loop: each of its styles inherits from all the others.
                hides = chain
                    .Skip(chain.IndexOf(id))
                    .Any(x => _styles[x].Hides);
                break;
            }

            chain.Add(id);
        }

        for (var i = chain.Count - 1; i >= 0; i--)
        {
            hides |= _styles[chain[i]].Hides;
            _hides[chain[i]] = hides;
        }

        return hides;
    }

    private string? Applied(string? styleId, WordStyleType type)
        => styleId != null && _styles.ContainsKey(styleId) ? styleId : _defaults.GetValueOrDefault(type);

    // The style that applies and what it is based on, nearest first.
    private IEnumerable<Style> Chain(string? styleId, WordStyleType type = WordStyleType.Paragraph)
    {
        styleId = Applied(styleId, type);
        for (var i = 0; i < MaxInheritance && styleId != null && _styles.TryGetValue(styleId, out var style); i++)
        {
            yield return style;
            styleId = style.BasedOn;
        }
    }

    private sealed class Style
    {
        public string? BasedOn { get; set; }

        public int? Heading { get; set; }

        public bool Hides { get; set; }

        public WordFonts Fonts { get; set; }

        public string? ListNumber { get; set; }

        public int? ListLevel { get; set; }
    }
}

internal enum WordStyleType
{
    Paragraph = 1,
    Character = 2,
    Table = 3
}
