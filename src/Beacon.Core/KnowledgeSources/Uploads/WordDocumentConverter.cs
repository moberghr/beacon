using System.Text;
using System.Xml;

namespace Beacon.Core.KnowledgeSources.Uploads;

/// <summary>
/// Turns the body of a Word document into Markdown: headings, paragraphs, lists (nested, numbered as the document numbers
/// them or not, <see cref="WordNumbering"/>) and tables (first row as header; a table inside a table becomes text of its cell). Left out and counted: deleted and hidden text, also in
/// deleted, hidden and merged-away rows and cells at any depth, in a field's code and in the result of a field that shows
/// none; a content control's prompt; images and other drawings, ink, text a symbol font shows as something else (<see cref="WordFonts"/>), formulas, old form fields'
/// lists and check boxes, comments, foot- and endnotes and embedded documents. Of alternative content only the first
/// alternative is read, or the fallback without one. The document's own characters read as text, never as Markdown or HTML
/// (<see cref="MarkdownText"/>). Text a style may hide is left out (<see cref="WordStyles"/>), unless
/// the run's own formatting shows it. Page headers and footers are not read.
/// The markup is read once, forward only and without recursion, within the bounds of <see cref="WordDocumentPackage"/> and
/// one on the text produced.
/// </summary>
internal sealed class WordDocumentConverter
{
    private const int MaxListLevel = WordNumbering.MaxLevel;

    // What Markdown indents an item under the one above it.
    private const int ListIndent = 4;

    // Word's own bound on a table's columns.
    private const int MaxSpan = 63;

    // What an empty cell adds to the text.
    private const int MinCellText = 3;

    private const string Compatibility = "http://schemas.openxmlformats.org/markup-compatibility/2006";

    // Fields whose value is "None" in the specification (ECMA-376 part 1, 17.16.5), and PRIVATE: what one stores as its
    // result, such as a bookmark's text, is not on the page.
    private static readonly HashSet<string> FieldsWithoutResult = new(StringComparer.OrdinalIgnoreCase)
    {
        "ADVANCE", "ASK", "NEXT", "NEXTIF", "PRINT", "PRIVATE", "RD", "SET", "SKIPIF", "TA", "TC", "XE"
    };

    // Fields that show a part of their code, which is not read.
    private static readonly HashSet<string> FieldsShowingCode = new(StringComparer.OrdinalIgnoreCase)
    {
        "EQ", "GOTOBUTTON", "MACROBUTTON", "SYMBOL"
    };

    private const string Transitional = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    private const string Strict = "http://purl.oclc.org/ooxml/wordprocessingml/main";

    private readonly WordStyles _styles;
    private readonly WordNumbering _numbering;
    private readonly int _maxText;
    private readonly StringBuilder _output = new();
    private readonly StringBuilder _paragraph = new();
    private readonly StringBuilder _cell = new();

    private bool _hasText;
    private int _leftOut;
    private string? _title;
    private int _lastListLevel = -1;

    // The Markdown lists being written, by level; those up to the last list level are open.
    private readonly OpenList[] _lists = new OpenList[MaxListLevel + 1];

    // The paragraph being read.
    private bool _inParagraphProperties;
    private string? _style;
    private int? _outline;
    private string? _listNumber;
    private int? _listLevel;
    private bool _markIsHidden;

    // The run being read.
    private Run? _run;
    private bool _inRunProperties;
    private bool _inText;

    // The fields being read, innermost on top, and how many of them hide what they hold now. A simple field is one element.
    private readonly Stack<Field> _fields = new();
    private readonly Stack<bool> _simpleFields = new();
    private int _hidingFields;
    private bool _inFieldCode;

    // The content controls being read, and for each alternative content whether one of its alternatives was read.
    private readonly Stack<Place> _controls = new();
    private readonly Stack<bool> _alternatives = new();

    // The tables being read, outermost first. Only the outermost becomes a table.
    private readonly List<Table> _tables = [];
    private bool _inRowProperties;
    private bool _inCellProperties;
    private List<List<string>> _rows = [];
    private List<string> _cells = [];
    private int _cellSpan;
    private int _tableCells;

    private WordDocumentConverter(WordStyles styles, WordNumbering numbering, int maxText)
    {
        _styles = styles;
        _numbering = numbering;
        _maxText = maxText;
    }

    public static (string? Title, string Content, int LeftOut) Convert(byte[] file, int maxTextBytes, CancellationToken cancellationToken)
    {
        try
        {
            using var package = WordDocumentPackage.Open(file, cancellationToken);
            var converter = new WordDocumentConverter(WordStyles.Read(package, cancellationToken), WordNumbering.Read(package, cancellationToken), maxTextBytes);
            using var body = package.Body(cancellationToken);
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
                case XmlNodeType.Element when IsAlternativeContent(reader) && !reader.IsEmptyElement:
                    _alternatives.Push(false);
                    break;
                case XmlNodeType.EndElement when IsAlternativeContent(reader):
                    _alternatives.Pop();
                    break;
                case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace when _inFieldCode && _fields.TryPeek(out var field):
                    field.AddCode(reader.Value);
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
            return reader.NamespaceURI == Compatibility
                ? reader.LocalName is "Choice" or "Fallback" && !TakeAlternative()
                : Counted(reader.LocalName is "oMath" or "oMathPara" or "contentPart");
        }

        switch (reader.LocalName)
        {
            // What a property was before a tracked change, and a deleted field's instruction.
            case "pPrChange" or "rPrChange" or "tblPrChange" or "trPrChange" or "tcPrChange" or "sectPrChange" or "delInstrText":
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
            case "del" or "moveFrom" or "delText" or "drawing" or "pict" or "object" or "altChunk" or "subDoc" or "contentPart" or "ddList" or "checkBox" or "commentReference" or "footnoteReference" or "endnoteReference":
                return Counted(true);
            default:
                return false;
        }
    }

    // The alternatives repeat each other: the first one is read, and the fallback only without any.
    private bool TakeAlternative()
    {
        if (!_alternatives.TryPop(out var taken))
        {
            return true;
        }

        _alternatives.Push(true);

        return !taken;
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
                (_style, _outline, _listNumber, _listLevel, _markIsHidden) = (null, null, null, null, false);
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
            case "rFonts" when _inRunProperties:
                _run!.Fonts = WordFonts.Read(reader);
                break;
            case "vanish" when _inRunProperties:
                _run!.Hidden = WordStyles.IsOn(reader);
                break;
            // The paragraph's mark: hidden, a paragraph without text shows no list number either.
            case "vanish" when _inParagraphProperties:
                _markIsHidden = WordStyles.IsOn(reader);
                break;
            case "fldChar":
                ReadField(reader.GetAttribute("fldCharType", reader.NamespaceURI));
                break;
            case "instrText":
                _inFieldCode = true;
                break;
            case "fldSimple":
                var simple = new Field();
                simple.AddCode(reader.GetAttribute("instr", reader.NamespaceURI) ?? string.Empty);
                _simpleFields.Push(simple.HasNoResult);
                _hidingFields += simple.HasNoResult ? 1 : 0;
                break;
            case "sdt":
                _controls.Push(new Place());
                break;
            case "showingPlcHdr" when _controls.Count > 0 && WordStyles.IsOn(reader):
                _controls.Peek().LeaveOut();
                break;
            case "sym" when _run != null:
                LeaveOutSymbol();
                break;
            case "t" when _run != null:
                _inText = true;
                break;
            case "tab" or "ptab" when _run != null && !_inRunProperties:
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
            case "gridBefore" when _inRowProperties && _tables.Count == 1 && _cells.Count == 0:
                AddEmptyCells(SpanOf(reader));
                break;
            case "hidden" when _inRowProperties && WordStyles.IsOn(reader):
                _tables[^1].Row.LeaveOut();
                break;
            case "tc" when _tables.Count > 0:
                _tables[^1].Cell = new Place();
                if (_tables.Count == 1)
                {
                    _cell.Clear();
                    _cellSpan = 1;
                }

                break;
            case "gridSpan" when _inCellProperties && _tables.Count == 1:
                _cellSpan = Math.Max(SpanOf(reader), 1);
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
            case "instrText":
                _inFieldCode = false;
                break;
            case "fldSimple":
                _hidingFields -= _simpleFields.Pop() ? 1 : 0;
                break;
            case "sdt":
                _controls.Pop();
                break;
            case "trPr":
                _inRowProperties = false;
                break;
            case "tcPr":
                _inCellProperties = false;
                break;
            case "tc" when _tables.Count == 1:
                _cells.Add(_cell.ToString());
                _tableCells++;
                AddEmptyCells(_cellSpan - 1);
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
        // Ordinary text in a field's code is part of it.
        if (_fields.TryPeek(out var field))
        {
            field.AddCode(text);
        }

        var place = HidingPlace(_run!);
        if (place == null)
        {
            var fonts = _run!.Fonts.Over(_styles.FontsOf(_run.Style, _style));
            if (text.Any(x => IsSymbol(x) || fonts.Disguise(x)))
            {
                Counted(true);
                text = string.Concat(text.Where(x => !IsSymbol(x) && !fonts.Disguise(x)));
            }

            _paragraph.Append(MarkdownText.Normalize(text));
            RequireWithinLimit(_paragraph.Length);

            return;
        }

        // Once for the row, the cell or the run, and only when it held something.
        if (!place.IsCounted && !string.IsNullOrWhiteSpace(text))
        {
            place.IsCounted = Counted(true);
        }
    }

    // How Word stores text typed in a symbol font: as private characters, which mean something only in that font.
    private static bool IsSymbol(char character) => character is >= '\uF000' and <= '\uF0FF';

    // Its font decides what a symbol looks like, so there is no text to keep.
    private void LeaveOutSymbol()
    {
        var place = HidingPlace(_run!);
        if (place is { IsCounted: true })
        {
            return;
        }

        Counted(true);
        if (place != null)
        {
            place.IsCounted = true;
        }
    }

    // The row, cell, content control or run that keeps the run's text off the page; null when it is shown.
    private Place? HidingPlace(Run run)
    {
        return _tables
            .SelectMany(x => new[] { x.Row, x.Cell })
            .Concat(_controls)
            .FirstOrDefault(x => x.IsLeftOut)
            ?? (_hidingFields > 0 || IsHidden(run) ? run.Place : null);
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

    // From its begin to its separator a field holds its code; then, to its end, the result, which Word shows for most.
    private void ReadField(string? type)
    {
        if (type == "begin")
        {
            _fields.Push(new Field());
            _hidingFields++;

            return;
        }

        if (!_fields.TryPeek(out var field))
        {
            return;
        }

        if (type == "separate" && field.InCode)
        {
            field.InCode = false;
            _hidingFields -= field.HasNoResult ? 0 : 1;
        }

        if (type == "end")
        {
            _fields.Pop();
            _hidingFields -= field.InCode || field.HasNoResult ? 1 : 0;
            Counted(field.InCode && field.ShowsItsCode);
        }
    }

    private void EndParagraph()
    {
        var text = _paragraph.ToString().Trim();
        _paragraph.Clear();
        var styled = _styles.ListOf(_style);
        var number = _listNumber ?? styled.Number;
        var isItem = number is not (null or "0");
        var level = Math.Min(_listLevel ?? styled.Level, MaxListLevel);

        // Word numbers every list paragraph it shows: also a heading, one in a table and one without text, which are not
        // written as items here.
        var marker = isItem && (text.Length > 0 || ShowsEmptyParagraph()) ? _numbering.Next(number!, level) : default;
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

        _hasText |= UploadedDocumentExtractor.HasText(text);
        var heading = _outline == null ? _styles.HeadingOf(_style) : WordStyles.HeadingOfOutline(_outline);
        if (heading != null)
        {
            var line = OneLine(text);
            _title ??= line;
            Write($"{new string('#', heading.Value)} {MarkdownText.Heading(line)}", "\n\n");
            _lastListLevel = -1;

            return;
        }

        if (!isItem)
        {
            Write(MarkdownText.Paragraph(text), "\n\n");
            _lastListLevel = -1;

            return;
        }

        WriteItem(marker, level, MarkdownText.Item(OneLine(text)));
    }

    // Whether Word shows a paragraph that has no text to show, and so counts it in its list.
    private bool ShowsEmptyParagraph()
    {
        return !_markIsHidden
            && !_styles.Hides(_style, WordStyleType.Paragraph)
            && !_tables.Any(x => x.Row.IsLeftOut || x.Cell.IsLeftOut);
    }

    private void WriteItem(WordListMarker marker, int level, string text)
    {
        // An item is never indented more than one level below the item before it, which Markdown would read as code.
        var shown = Math.Min(level, _lastListLevel + 1);
        var before = shown <= _lastListLevel ? _lists[shown] : (OpenList?)null;

        // Markdown numbers a list from its first item on. Where the document's numbers do not go on by one, a new list
        // starts: one whose numbers end in the other character, which is what tells two lists in a row apart.
        var follows = before is { IsBullet: false } && !marker.IsBullet;
        var continues = follows && marker.Number == before!.Value.Number + 1;
        var closing = !follows ? '.' : continues ? before!.Value.Closing : before!.Value.Closing == '.' ? ')' : '.';

        // At most nine digits, so always a list marker. A number that is not told is written as before: 1 for every item.
        var written = marker.IsBullet ? "-" : $"{marker.Number ?? 1}{closing}";

        // Under the text of the item above, which a long number moves to the right.
        var indent = shown == 0 ? 0 : Math.Max(shown * ListIndent, _lists[shown - 1].TextColumn);

        // After text, only a list that starts at 1 is a list to Markdown: any other needs an empty line before it.
        var needsEmptyLine = _lastListLevel < 0 || (!marker.IsBullet && !continues && marker.Number is not (null or 1));
        Write($"{new string(' ', indent)}{written} {text}", needsEmptyLine ? "\n\n" : "\n");
        _lists[shown] = new OpenList(marker.IsBullet, marker.Number, closing, indent + written.Length + 1);
        _lastListLevel = shown;
    }

    // The columns a merged cell covers, and those before a row that starts further right. A few bytes of the file make many
    // of them, so they are held to the text's limit before the table is written.
    private void AddEmptyCells(int count)
    {
        _cells.AddRange(Enumerable.Repeat(string.Empty, count));
        _tableCells += count;
        RequireWithinLimit((long)_tableCells * MinCellText);
    }

    private static int SpanOf(XmlReader reader) => Math.Min(WordStyles.Number(WordStyles.Value(reader)) ?? 0, MaxSpan);

    private void EndRow()
    {
        if (_cells.All(x => x.Length == 0))
        {
            _tableCells -= _cells.Count;

            return;
        }

        _rows.Add(_cells);
    }

    private void EndTable()
    {
        _lastListLevel = -1;
        var rows = _rows;
        _rows = [];
        _tableCells = 0;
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
                _hasText |= UploadedDocumentExtractor.HasText(cell);
                Write($" {MarkdownText.Cell(cell)} |", string.Empty);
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
    private void RequireWithinLimit(long characters)
    {
        if (characters > _maxText)
        {
            throw UploadedDocumentExtractor.TextTooLarge(_maxText);
        }
    }

    private static string OneLine(string text) => text.Replace('\n', ' ');

    internal static bool IsWord(XmlReader reader) => reader.NamespaceURI is Transitional or Strict;

    private static bool IsAlternativeContent(XmlReader reader) => reader.LocalName == "AlternateContent" && reader.NamespaceURI == Compatibility;

    // A field, known by the first word of its code, which may be spread over several runs.
    private sealed class Field
    {
        private const int MaxName = 32;

        private readonly StringBuilder _name = new();
        private bool _isWhole;

        public bool InCode { get; set; } = true;

        public bool HasNoResult => FieldsWithoutResult.Contains(_name.ToString());

        public bool ShowsItsCode => FieldsShowingCode.Contains(_name.ToString());

        public void AddCode(string code)
        {
            foreach (var character in code)
            {
                if (_isWhole || !InCode)
                {
                    return;
                }

                if (!char.IsWhiteSpace(character))
                {
                    _name.Append(character);
                }

                _isWhole = _name.Length > MaxName || (_name.Length > 0 && char.IsWhiteSpace(character));
            }
        }
    }

    private sealed class Run(Run? outer)
    {
        public Run? Outer { get; } = outer;

        public string? Style { get; set; }

        public WordFonts Fonts { get; set; }

        /// <summary>What its own formatting says; null when it says nothing.</summary>
        public bool? Hidden { get; set; }

        public bool IsDeleted { get; set; }

        public Place Place { get; } = new();
    }

    // A Markdown list: what its last item was marked with, and the column its text starts in.
    private readonly record struct OpenList(bool IsBullet, int? Number, char Closing, int TextColumn);

    private sealed class Table
    {
        public bool StyleHides { get; set; }

        public Place Row { get; set; } = new();

        public Place Cell { get; set; } = new();
    }

    // A row, a cell, a content control or a run: whether its text is left out, and whether that was counted.
    private sealed class Place
    {
        public bool IsLeftOut { get; private set; }

        public bool IsCounted { get; set; }

        public void LeaveOut() => IsLeftOut = true;
    }
}
