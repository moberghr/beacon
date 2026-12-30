using System.Xml;

namespace Beacon.Core.KnowledgeSources.Uploads;

/// <summary>
/// The fonts formatting names for ordinary letters (<see cref="Ascii"/>) and for the rest of Latin 1
/// (<see cref="HighAnsi"/>); null for one it does not name, empty for one of the theme. What it is for: in a font of pictures
/// a letter shows as something else, so what is stored is not what the page says. Only fonts known by name count.
/// </summary>
internal readonly record struct WordFonts(string? Ascii, string? HighAnsi)
{
    // Draws letters as Greek, and digits and most marks as themselves.
    private const string Symbol = "Symbol";

    private static readonly HashSet<string> Pictures = new(StringComparer.OrdinalIgnoreCase)
    {
        "Wingdings", "Wingdings 2", "Wingdings 3", "Webdings", "Marlett", "ZapfDingbats", "Zapf Dingbats", "ITC Zapf Dingbats", "Monotype Sorts",
        "MT Extra", "MS Outlook", "MS Reference Specialty", "Bookshelf Symbol 7"
    };

    /// <summary>The fonts of an <c>rFonts</c> element. A theme font takes the place of a named one.</summary>
    public static WordFonts Read(XmlReader reader)
    {
        return new WordFonts(Named("ascii"), Named("hAnsi"));

        string? Named(string name)
            => reader.GetAttribute($"{name}Theme", reader.NamespaceURI) == null ? reader.GetAttribute(name, reader.NamespaceURI) : string.Empty;
    }

    public static bool IsPictureFont(string? font) => font != null && Pictures.Contains(font);

    public static bool IsSymbolFont(string? font) => IsPictureFont(font) || Symbol.Equals(font, StringComparison.OrdinalIgnoreCase);

    /// <summary>These fonts, and the other's where these name none.</summary>
    public WordFonts Over(WordFonts other) => new(Ascii ?? other.Ascii, HighAnsi ?? other.HighAnsi);

    /// <summary>Whether the page shows a picture or another letter for the character. A font has none for a letter beyond Latin 1.</summary>
    public bool Disguise(char character)
    {
        var font = character < '\u0080' ? Ascii : HighAnsi;
        if (font == null || character > '\u00FF' || char.IsWhiteSpace(character))
        {
            return false;
        }

        return IsPictureFont(font)
            || (IsSymbolFont(font)
                && (char.IsAsciiLetter(character) || character >= '\u0080' || character is '"' or '$' or '\'' or '@' or '\\' or '^' or '`'));
    }
}
