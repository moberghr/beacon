using System.Globalization;
using System.Xml;

namespace Beacon.Core.KnowledgeSources.Uploads;

/// <summary>
/// What a Word document's styles and numbering say about a paragraph's place: its heading level, whether its text is hidden,
/// and the list it belongs to. Styles inherit (<c>basedOn</c>), looked up over at most <see cref="MaxInheritance"/> steps, so
/// a loop ends.
/// </summary>
internal sealed class WordStyles
{
    private const int MaxInheritance = 20;

    private readonly Dictionary<string, Style> _styles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _listOfNumber = new(StringComparer.Ordinal);
    private readonly HashSet<(string List, int Level)> _bullets = [];

    public static WordStyles Read(WordDocumentPackage package, CancellationToken cancellationToken)
    {
        var styles = new WordStyles();
        using (var reader = package.Styles())
        {
            if (reader != null)
            {
                styles.ReadStyles(package, reader, cancellationToken);
            }
        }

        using (var reader = package.Numbering())
        {
            if (reader != null)
            {
                styles.ReadNumbering(package, reader, cancellationToken);
            }
        }

        return styles;
    }

    /// <summary>1 to 6 for a heading style, else null.</summary>
    public int? HeadingOf(string? styleId)
    {
        return Chain(styleId)
            .Select(x => x.Heading)
            .FirstOrDefault(x => x != null);
    }

    public bool IsHidden(string? styleId)
    {
        return Chain(styleId)
            .Select(x => x.Hidden)
            .FirstOrDefault(x => x != null) == true;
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
        while (package.Read(reader, cancellationToken))
        {
            if (reader.NodeType != XmlNodeType.Element)
            {
                continue;
            }

            if (reader.LocalName == "style")
            {
                style = new Style();
                if (reader.GetAttribute("styleId", reader.NamespaceURI) is { } id)
                {
                    _styles.TryAdd(id, style);
                }

                continue;
            }

            if (style == null)
            {
                continue;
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
                    style.Hidden = IsOn(reader);
                    break;
                case "numId":
                    style.ListNumber = Value(reader);
                    break;
                case "ilvl":
                    style.ListLevel = Number(Value(reader));
                    break;
            }
        }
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

    private IEnumerable<Style> Chain(string? styleId)
    {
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

        public bool? Hidden { get; set; }

        public string? ListNumber { get; set; }

        public int? ListLevel { get; set; }
    }
}
