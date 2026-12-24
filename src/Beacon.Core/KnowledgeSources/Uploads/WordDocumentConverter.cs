using System.Text;
using System.Xml;

namespace Beacon.Core.KnowledgeSources.Uploads;

/// <summary>
/// Turns the body of a Word document into Markdown: headings, paragraphs, lists (nested, numbered or not) and tables (first
/// row as header; a table inside a table becomes text of its cell). Left out and counted: deleted and hidden text, also in
/// deleted, hidden and merged-away rows and cells at any depth and in a field's code; images and other drawings, formulas,
/// comments, foot- and endnotes and embedded documents. Text a style may hide is left out (<see cref="WordStyles"/>), unless
/// the run's own formatting shows it. Page headers and footers are not read.
/// The markup is read once, forward only and without recursion, within the bounds of <see cref="WordDocumentPackage"/> and
/// one on the text produced.
/// </summary>
internal sealed class WordDocumentConverter
{
    private const int MaxListLevel = 8;

    private const string Transitional = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    private const string Strict = "http://purl.oclc.org/ooxml/wordprocessingml/main";

    private readonly WordStyles _styles;
    private readonly int _maxText;
    private readonly StringBuilder _output = new();
    private readonly StringBuilder _paragraph = new();
    private readonly StringBuilder _cell = new();

    private bool _hasText;
    private int _leftOut;
    private string? _title;
    private int _lastListLevel = -1;

    // The paragraph being read.
    private bool _inParagraphProperties;
    private string? _style;
    private int? _outline;
    private string? _listNumber;
    private int? _listLevel;

    // The run being read.
    private Run? _run;
    private bool _inRunProperties;
    private bool _inText;

    // The fields being read, innermost on top: true in a field's code, which Word shows only as the field's result.
    private readonly Stack<bool> _fields = new();

    // The tables being read, outermost first. Only the outermost becomes a table.
    private readonly List<Table> _tables = [];
    private bool _inRowProperties;
    private bool _inCellProperties;
    private List<List<string>> _rows = [];
    private List<string> _cells = [];

    private WordDocumentConverter(WordStyles styles, int maxText)
    {
        _styles = styles;
        _maxText = maxText;
    }

    public static (string? Title, string Content, int LeftOut) Convert(byte[] file, int maxTextBytes, CancellationToken cancellationToken)
    {
        try
        {
            using var package = WordDocumentPackage.Open(file, cancellationToken);
            var converter = new WordDocumentConverter(WordStyles.Read(package, cancellationToken), maxTextBytes);
            using var body = package.Body();
            converter.Read(package, body, cancellationToken);
            if (!converter._hasText)
            {
                throw UploadedDocumentExtractor.NoText();
            }

            return (converter._title, converter._output.ToString().Trim(), converter._leftOut);
        }
        catch (Exception ex) when (ex is InvalidDataException or XmlException or IOException or NotSupportedException)
        {
            // What the archive and XML readers throw on a damaged file; anything else is a bug and stays one.
            throw UploadedDocumentExtractor.Unreadable();
        }
    }

    private void Read(WordDocumentPackage package, XmlReader reader, CancellationToken cancellationToken)
    {
        package.Read(reader, cancellationToken);
        while (!reader.EOF)
        {
            if (reader.NodeType == XmlNodeType.Element && IsLeftOut(reader))
            {
                package.Skip(reader, cancellationToken);
                continue;
            }

            switch (reader.NodeType)
            {
                case XmlNodeType.Element when IsWord(reader):
                    Start(reader);
                    if (reader.IsEmptyElement)
                    {
                        End(reader.LocalName);
                    }

                    break;
                case XmlNodeType.EndElement when IsWord(reader):
                    End(reader.LocalName);
                    break;
                case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace when _inText:
                    // A line break inside text is a space, as in Word: only a break element ends a line.
                    AppendText(reader.Value.Replace('\r', ' ').Replace('\n', ' '));
                    break;
            }

            package.Read(reader, cancellationToken);
        }
    }

    // Elements passed over with everything in them. The ones that hold something a reader of the document sees, or once saw,
    // are counted.
    private bool IsLeftOut(XmlReader reader)
    {
        if (!IsWord(reader))
        {
            // A fallback repeats its alternative for older versions of Word.
            return reader.LocalName == "Fallback" || Counted(reader.LocalName is "oMath" or "oMathPara");
        }

        switch (reader.LocalName)
        {
            // What a property was before a tracked change, and a field's instruction (its result is ordinary text).
            case "pPrChange" or "rPrChange" or "tblPrChange" or "trPrChange" or "tcPrChange" or "sectPrChange" or "instrText" or "delInstrText":
                return true;
            case "del" or "moveFrom" when _inRowProperties:
                _tables[^1].Row.LeaveOut();

                return true;
            case "del" or "moveFrom" when _inRunProperties:
                _run!.IsDeleted = true;

                return true;
            // The paragraph's mark only: its deleted text says so itself.
            case "del" or "moveFrom" when _inParagraphProperties:
                return true;
            case "del" or "moveFrom" or "delText" or "drawing" or "pict" or "object" or "altChunk" or "subDoc" or "commentReference" or "footnoteReference" or "endnoteReference":
                return Counted(true);
            default:
                return false;
        }
    }

    private bool Counted(bool leftOut)
    {
        _leftOut += leftOut ? 1 : 0;

        return leftOut;
    }

    private void Start(XmlReader reader)
    {
        switch (reader.LocalName)
        {
            case "p":
                _paragraph.Clear();
                (_style, _outline, _listNumber, _listLevel) = (null, null, null, null);
                break;
            case "pPr":
                _inParagraphProperties = true;
                break;
            case "pStyle" when _inParagraphProperties:
                _style = WordStyles.Value(reader);
                break;
            case "outlineLvl" when _inParagraphProperties:
                _outline = WordStyles.Number(WordStyles.Value(reader));
                break;
            case "numId" when _inParagraphProperties:
                _listNumber = WordStyles.Value(reader);
                break;
            case "ilvl" when _inParagraphProperties:
                _listLevel = WordStyles.Number(WordStyles.Value(reader));
                break;
            case "r":
                // A phonetic guide holds runs inside a run.
                _run = new Run(_run);
                break;
            case "rPr" when _run != null:
                _inRunProperties = true;
                break;
            case "rStyle" when _inRunProperties:
                _run!.Style = WordStyles.Value(reader);
                break;
            case "vanish" when _inRunProperties:
                _run!.Hidden = WordStyles.IsOn(reader);
                break;
            case "fldChar":
                ReadField(reader.GetAttribute("fldCharType", reader.NamespaceURI));
                break;
            case "t" when _run != null:
                _inText = true;
                break;
            case "tab" when _run != null && !_inRunProperties:
                AppendText(" ");
                break;
            case "br" or "cr" when _run != null:
                AppendText("\n");
                break;
            case "noBreakHyphen" when _run != null:
                AppendText("-");
                break;
            case "tbl":
                _tables.Add(new Table { StyleHides = _styles.Hides(null, WordStyleType.Table) });
                break;
            case "tblStyle" when _tables.Count > 0:
                _tables[^1].StyleHides = _styles.Hides(WordStyles.Value(reader), WordStyleType.Table);
                break;
            case "tr" when _tables.Count > 0:
                _tables[^1].Row = new Place();
                if (_tables.Count == 1)
                {
                    _cells = [];
                }

                break;
            case "trPr" when _tables.Count > 0:
                _inRowProperties = true;
                break;
            case "hidden" when _inRowProperties && WordStyles.IsOn(reader):
                _tables[^1].Row.LeaveOut();
                break;
            case "tc" when _tables.Count > 0:
                _tables[^1].Cell = new Place();
                if (_tables.Count == 1)
                {
                    _cell.Clear();
                }

                break;
            case "tcPr" when _tables.Count > 0:
                _inCellProperties = true;
                break;
            // A deleted cell, or one merged into the cell above or before it: Word shows none of its text.
            case "cellDel" when _inCellProperties:
            case "vMerge" or "hMerge" when _inCellProperties && WordStyles.Value(reader) != "restart":
            case "cellMerge" when _inCellProperties && reader.GetAttribute("vMerge", reader.NamespaceURI) == "cont":
                _tables[^1].Cell.LeaveOut();
                break;
        }
    }

    private void End(string name)
    {
        switch (name)
        {
            case "p":
                EndParagraph();
                break;
            case "pPr":
                _inParagraphProperties = false;
                break;
            case "r":
                _run = _run?.Outer;
                break;
            case "rPr":
                _inRunProperties = false;
                break;
            case "t":
                _inText = false;
                break;
            case "trPr":
                _inRowProperties = false;
                break;
            case "tcPr":
                _inCellProperties = false;
                break;
            case "tc" when _tables.Count == 1:
                _cells.Add(_cell.ToString());
                break;
            case "tr" when _tables.Count == 1:
                EndRow();
                break;
            case "tbl" when _tables.Count > 0:
                _tables.RemoveAt(_tables.Count - 1);
                if (_tables.Count == 0)
                {
                    EndTable();
                }

                break;
        }
    }

    private void AppendText(string text)
    {
        var place = _tables
            .SelectMany(x => new[] { x.Row, x.Cell })
            .Append(_run!.Place)
            .FirstOrDefault(x => x.IsLeftOut);
        if (place == null && (IsHidden(_run) || _fields.Contains(true)))
        {
            place = _run.Place;
        }

        if (place == null)
        {
            _paragraph.Append(text);
            RequireWithinLimit(_paragraph.Length);

            return;
        }

        // Once for the row, the cell or the run, and only when it held something.
        if (!place.IsCounted && !string.IsNullOrWhiteSpace(text))
        {
            place.IsCounted = Counted(true);
        }
    }

    private bool IsHidden(Run run)
    {
        var hidden = run.IsDeleted
            || (run.Hidden
                ?? (_styles.Hides(run.Style, WordStyleType.Character)
                    || _styles.Hides(_style, WordStyleType.Paragraph)
                    || _tables.Any(x => x.StyleHides)));

        return hidden || (run.Outer != null && IsHidden(run.Outer));
    }

    // From its begin to its separator a field holds its code; then, to its end, the result Word shows.
    private void ReadField(string? type)
    {
        if (type == "begin")
        {
            _fields.Push(true);

            return;
        }

        if (type is "separate" or "end" && _fields.TryPop(out _) && type == "separate")
        {
            _fields.Push(false);
        }
    }

    private void EndParagraph()
    {
        var text = _paragraph.ToString().Trim();
        _paragraph.Clear();
        if (text.Length == 0)
        {
            return;
        }

        if (_tables.Count > 0)
        {
            _cell.Append(_cell.Length == 0 ? string.Empty : " ").Append(OneLine(text));
            RequireWithinLimit(_cell.Length);

            return;
        }

        _hasText |= text.Any(char.IsLetterOrDigit);
        var heading = _outline == null ? _styles.HeadingOf(_style) : WordStyles.HeadingOfOutline(_outline);
        if (heading != null)
        {
            var line = OneLine(text);
            _title ??= line;
            Write($"{new string('#', heading.Value)} {line}", "\n\n");
            _lastListLevel = -1;

            return;
        }

        var styled = _styles.ListOf(_style);
        var number = _listNumber ?? styled.Number;
        if (number is null or "0")
        {
            Write(Escaped(text), "\n\n");
            _lastListLevel = -1;

            return;
        }

        // An item is never indented more than one level below the item before it, which Markdown would read as code.
        var level = Math.Min(_listLevel ?? styled.Level, MaxListLevel);
        var shown = Math.Min(level, _lastListLevel + 1);
        var marker = _styles.IsBullet(number, level) ? "-" : "1.";
        Write($"{new string(' ', shown * 4)}{marker} {OneLine(text)}", _lastListLevel < 0 ? "\n\n" : "\n");
        _lastListLevel = shown;
    }

    private void EndRow()
    {
        if (_cells.All(x => x.Length == 0))
        {
            return;
        }

        _rows.Add(_cells);
    }

    private void EndTable()
    {
        _lastListLevel = -1;
        var rows = _rows;
        _rows = [];
        if (rows.Count == 0)
        {
            return;
        }

        var columns = rows.Max(x => x.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            Write("|", i == 0 ? "\n\n" : "\n");
            for (var j = 0; j < columns; j++)
            {
                var cell = j < rows[i].Count ? rows[i][j] : string.Empty;
                _hasText |= cell.Any(char.IsLetterOrDigit);
                Write($" {cell.Replace("|", "\\|", StringComparison.Ordinal)} |", string.Empty);
            }

            if (i > 0)
            {
                continue;
            }

            Write("|", "\n");
            for (var j = 0; j < columns; j++)
            {
                Write(" --- |", string.Empty);
            }
        }
    }

    private void Write(string text, string separator)
    {
        if (_output.Length > 0)
        {
            _output.Append(separator);
        }

        _output.Append(text);
        RequireWithinLimit(_output.Length);
    }

    // A character is at least one byte; the exact size is checked once the text is whole.
    private void RequireWithinLimit(int characters)
    {
        if (characters > _maxText)
        {
            throw UploadedDocumentExtractor.TextTooLarge(_maxText);
        }
    }

    // Ordinary text keeps reading as text on each of its lines: none opens a heading or a code block, nor turns the line
    // above into a heading.
    private static string Escaped(string text)
    {
        return string.Join('\n', text.Split('\n').Select(EscapedLine));
    }

    private static string EscapedLine(string line)
    {
        var text = line.Trim();
        var isMarkup = text.StartsWith('#')
            || text.StartsWith("```", StringComparison.Ordinal)
            || text.StartsWith("~~~", StringComparison.Ordinal)
            || (text.Length > 0 && (text.All(x => x == '=') || text.All(x => x == '-')));

        return isMarkup ? "\\" + text : line;
    }

    private static string OneLine(string text) => text.Replace('\n', ' ');

    private static bool IsWord(XmlReader reader) => reader.NamespaceURI is Transitional or Strict;

    private sealed class Run(Run? outer)
    {
        public Run? Outer { get; } = outer;

        public string? Style { get; set; }

        /// <summary>What its own formatting says; null when it says nothing.</summary>
        public bool? Hidden { get; set; }

        public bool IsDeleted { get; set; }

        public Place Place { get; } = new();
    }

    private sealed class Table
    {
        public bool StyleHides { get; set; }

        public Place Row { get; set; } = new();

        public Place Cell { get; set; } = new();
    }

    // A row, a cell or a run: whether its text is left out, and whether that was counted.
    private sealed class Place
    {
        public bool IsLeftOut { get; private set; }

        public bool IsCounted { get; set; }

        public void LeaveOut() => IsLeftOut = true;
    }
}
