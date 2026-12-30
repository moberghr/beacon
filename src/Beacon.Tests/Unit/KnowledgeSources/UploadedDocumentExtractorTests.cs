using System.Text;
using Beacon.Core.HostDocs;
using Beacon.Core.KnowledgeSources.Uploads;
using Beacon.Core.Models;
using Beacon.Tests.Common;
using FluentAssertions;
using NUnit.Framework;

namespace Beacon.Tests.Unit.KnowledgeSources;

/// <summary>
/// Reading an uploaded file: what Markdown and Word files become, what is left out and counted, and that a hostile or
/// damaged file is refused with a code, whole, without following anything it names and within its bounds.
/// </summary>
[TestFixture]
public class UploadedDocumentExtractorTests
{
    private const int MaxText = 512 * 1024;

    [Test]
    public void Markdown_KeepsItsText_AndTakesItsHeadingAsTitle()
    {
        var read = Extract("terms.md", "# Payment terms\n\nWithin **30** days.\n");

        read.Title.Should().Be("Payment terms");
        read.Content.Should().Contain("Within **30** days.");
        read.LeftOut.Should().Be(0);
    }

    [Test]
    public void ATitle_IsOneShortLine_AndFallsBackToTheFileName()
    {
        Extract("terms.markdown", "Within 30 days.").Title.Should().Be("terms");
        var controls = Extract("a.docx", WordFile.Of(WordFile.P("One&#x9;two", "<w:outlineLvl w:val=\"0\"/>")));
        controls.Title.Should().Be("One two");
        var huge = Extract("a.md", $"# {new string('x', HostDocumentParser.MaxTitleLength + 50)}\n\ntext");
        huge.Title.Length.Should().BeLessThanOrEqualTo(HostDocumentParser.MaxTitleLength);
    }

    [TestCase(new byte[] { 0x23, 0x20, 0xFF, 0xFE }, DocumentUploadCodes.FileUnreadable)]
    [TestCase(new byte[] { 0x61, 0x00, 0x62 }, DocumentUploadCodes.FileUnreadable)]
    [TestCase(new byte[] { 0x23, 0x20, 0x2D, 0x0A }, DocumentUploadCodes.NoText)]
    public void Markdown_ThatIsNoTextOrHasNone_IsRefused(byte[] file, string code)
    {
        CodeOf("a.md", file).Should().Be(code);
    }

    [TestCase("a.pdf", "x", DocumentUploadCodes.PdfNotSupported)]
    [TestCase("a.md", "%PDF-1.7", DocumentUploadCodes.PdfNotSupported)]
    [TestCase("a.docx", "%PDF-1.7", DocumentUploadCodes.PdfNotSupported)]
    [TestCase("a.docm", "PK", DocumentUploadCodes.FileTypeNotSupported)]
    [TestCase("a.html", "x", DocumentUploadCodes.FileTypeNotSupported)]
    [TestCase("a", "x", DocumentUploadCodes.FileTypeNotSupported)]
    [TestCase("a.docx", "plain text", DocumentUploadCodes.FileUnreadable)]
    [TestCase("a.docx", "PK\u0003\u0004 and no archive", DocumentUploadCodes.FileUnreadable)]
    public void AFileOfAnotherType_IsRefused(string fileName, string text, string code)
    {
        CodeOf(fileName, Encoding.UTF8.GetBytes(text)).Should().Be(code);
    }

    [Test]
    public void APasswordProtectedOrOldWordFile_IsRefusedAsSuch()
    {
        CodeOf("a.docx", [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0, 0]).Should().Be(DocumentUploadCodes.FileEncrypted);
    }

    [TestCase(WordFile.W)]
    [TestCase("http://purl.oclc.org/ooxml/wordprocessingml/main")]
    public void Word_HeadingsParagraphsListsAndTables_BecomeMarkdown(string ns)
    {
        var styles = "<w:style w:styleId=\"H1\"><w:name w:val=\"heading 1\"/></w:style><w:style w:styleId=\"Mine\"><w:basedOn w:val=\"H1\"/></w:style>";
        var numbering = "<w:abstractNum w:abstractNumId=\"0\"><w:lvl w:ilvl=\"0\"><w:start w:val=\"1\"/><w:numFmt w:val=\"decimal\"/></w:lvl><w:lvl w:ilvl=\"1\"><w:numFmt w:val=\"bullet\"/></w:lvl></w:abstractNum>"
            + "<w:num w:numId=\"3\"><w:abstractNumId w:val=\"0\"/></w:num>";
        var body = WordFile.P("Terms", "<w:pStyle w:val=\"Mine\"/>")
            + WordFile.P("# not a heading")
            + WordFile.P("First", "<w:numPr><w:ilvl w:val=\"0\"/><w:numId w:val=\"3\"/></w:numPr>")
            + WordFile.P("Inner", "<w:numPr><w:ilvl w:val=\"1\"/><w:numId w:val=\"3\"/></w:numPr>")
            + $"<w:tbl><w:tr><w:tc>{WordFile.P("Fee")}</w:tc><w:tc>{WordFile.P("a|b")}</w:tc></w:tr><w:tr><w:tc>{WordFile.P("5")}</w:tc></w:tr></w:tbl>";

        var read = Extract("a.docx", WordFile.Of(body, styles, numbering, ns));

        read.Title.Should().Be("Terms");
        read.Content.Should().Be(
            "# Terms\n\n\\# not a heading\n\n1. First\n    - Inner\n\n| Fee | a\\|b |\n| --- | --- |\n| 5 |  |");
        read.LeftOut.Should().Be(0);
    }

    // A reader of the document in Word does not see the deleted and hidden text, so the agents do not either.
    [Test]
    public void Word_DeletedHiddenAndEmbeddedParts_AreLeftOutAndCounted()
    {
        var body = "<w:p>"
            + "<w:r><w:t>Kept</w:t></w:r>"
            + "<w:del><w:r><w:delText>sentinel-deleted</w:delText></w:r></w:del>"
            + "<w:r><w:rPr><w:vanish/></w:rPr><w:t>sentinel-hidden</w:t></w:r>"
            + "<w:r><w:rPr><w:rStyle w:val=\"Ghost\"/></w:rPr><w:t>sentinel-styled</w:t></w:r>"
            + "<w:r><w:drawing><w:p><w:r><w:t>sentinel-box</w:t></w:r></w:p></w:drawing></w:r>"
            + "<w:r><w:instrText>sentinel-field</w:instrText></w:r>"
            + "<m:oMath><m:r>sentinel-formula</m:r></m:oMath>"
            + "</w:p>";
        var styles = "<w:style w:styleId=\"Ghost\"><w:rPr><w:vanish/></w:rPr></w:style>";

        var read = Extract("a.docx", WordFile.Of(body, styles));

        read.Content.Should().Be("Kept");
        read.LeftOut.Should().Be(5, "the field's instruction is no content");
    }

    // The markup Word writes for each way it hides or removes text while the text stays in the file.
    [TestCaseSource(nameof(TextWordDoesNotShow))]
    public void Word_TextItDoesNotShow_IsLeftOutAndCounted(string body, string styles, int leftOut)
    {
        var read = Extract("a.docx", WordFile.Of(WordFile.P("Kept before") + body + WordFile.P("Kept after"), styles));

        read.Content.Should().NotContain("SENTINEL")
            .And.Contain("Kept before").And.Contain("Kept after");
        read.LeftOut.Should().Be(leftOut);
    }

    // What looks like hiding and is not: the text is on the page in Word.
    [TestCaseSource(nameof(TextWordShows))]
    public void Word_TextItShows_IsKept(string body, string styles, string expected)
    {
        var read = Extract("a.docx", WordFile.Of(body, styles));

        read.Content.Should().Contain(expected).And.NotContain("CODE");
        read.LeftOut.Should().Be(0);
    }

    [Test]
    public void Word_ADeletedCell_StaysEmpty_SoTheColumnsLineUp()
    {
        var table = Table(Row(Cell("Fee") + Cell("SENTINEL", "<w:cellDel w:id=\"4\" w:author=\"A\" w:date=\"2026-12-01T10:00:00Z\"/>") + Cell("Term")) + Row(Cell("5") + Cell("6") + Cell("7")));

        Extract("a.docx", WordFile.Of(table)).Content.Should().Be("| Fee |  | Term |\n| --- | --- | --- |\n| 5 | 6 | 7 |");
    }

    // Text typed in a symbol font is stored as private characters that only the font gives a meaning.
    [Test]
    public void Word_TextOfASymbolFont_IsLeftOutAndCounted()
    {
        var read = Extract("a.docx", WordFile.Of(WordFile.P("Before \uF0B7\uF061 after") + WordFile.P("Plain")));

        read.Content.Should().Be("Before  after\n\nPlain");
        read.LeftOut.Should().Be(1);
    }

    // In a font of pictures ordinary letters show as something else: "J" in Wingdings is a face. The run's own font counts,
    // else its styles', nearest first. Symbol keeps digits and most marks as they are; no font has a picture for "č".
    [TestCase("<w:rFonts w:ascii=\"Wingdings\" w:hAnsi=\"Wingdings\"/>", "J 5\u00E9", "")]
    [TestCase("<w:rFonts w:ascii=\"wingdings 2\"/>", "J\u00E9 \u010D", "\u00E9 \u010D")]
    [TestCase("<w:rFonts w:hAnsi=\"Webdings\"/>", "J\u00E9", "J")]
    [TestCase("<w:rFonts w:ascii=\"Symbol\" w:hAnsi=\"Symbol\"/>", "a = 5 (b)", "= 5 ()")]
    [TestCase("<w:rStyle w:val=\"Icon\"/>", "J", "")]
    [TestCase("<w:rStyle w:val=\"Icon\"/><w:rFonts w:ascii=\"Arial\"/>", "J", "J", 0)]
    [TestCase("<w:rStyle w:val=\"Icon\"/><w:rFonts w:asciiTheme=\"minorHAnsi\" w:ascii=\"Wingdings\"/>", "J", "J", 0)]
    [TestCase("<w:rFonts w:ascii=\"Segoe UI Symbol\" w:cs=\"Wingdings\"/>", "J", "J", 0)]
    [TestCase("<w:rFonts w:ascii=\"Wingdings\"/>", " ", "", 0)]
    [TestCase("", "J", "", 1, "<w:pStyle w:val=\"Icons\"/>")]
    [TestCase("<w:rStyle w:val=\"Twice\"/>", "J", "")]
    [TestCase("<w:rStyle w:val=\"OnTwice\"/>", "J", "")]
    [TestCase("<w:rStyle w:val=\"TwiceByBase\"/>", "J 5", "")]
    [TestCase("<w:rStyle w:val=\"OwnOnTwice\"/>", "J", "J", 0)]
    [TestCase("<w:rStyle w:val=\"Plain\"/>", "J", "J", 0, "<w:pStyle w:val=\"Icons\"/>")]
    public void Word_OrdinaryLettersInASymbolFont_AreLeftOutAndCounted(string run, string text, string expected, int leftOut = 1, string paragraph = "")
    {
        const string icons = "<w:rPr><w:rFonts w:ascii=\"Wingdings\" w:hAnsi=\"Wingdings\"/></w:rPr>";
        var styles = Style("paragraph", "Icons", icons) + Style("character", "IconBase", icons) + Style("character", "Icon", "<w:basedOn w:val=\"IconBase\"/>")
            + Style("character", "Plain", "<w:rPr><w:rFonts w:ascii=\"Arial\"/></w:rPr>")
            + Style("character", "Twice", "<w:rPr><w:rFonts w:ascii=\"Arial\"/></w:rPr>") + Style("character", "Twice", icons)
            + Style("character", "OnTwice", "<w:basedOn w:val=\"Twice\"/>")
            + Style("character", "OwnOnTwice", "<w:basedOn w:val=\"Twice\"/><w:rPr><w:rFonts w:ascii=\"Arial\"/></w:rPr>")
            + Style("character", "TwiceByBase", "<w:rPr><w:rFonts w:ascii=\"Symbol\"/></w:rPr>") + Style("character", "TwiceByBase", "<w:basedOn w:val=\"IconBase\"/>");
        var body = $"<w:p><w:r><w:t>Kept</w:t></w:r></w:p><w:p><w:pPr>{paragraph}</w:pPr><w:r><w:rPr>{run}</w:rPr><w:t>{text}</w:t></w:r></w:p>";

        var read = Extract("a.docx", WordFile.Of(body, styles));

        read.Content.Should().Be($"Kept\n\n{expected}".Trim());
        read.LeftOut.Should().Be(leftOut);
    }

    // A program may name the document's type only as the default for its file extension, as the Open XML SDK does.
    [TestCase("application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml", null)]
    [TestCase("application/vnd.ms-word.document.macroEnabled.main+xml", DocumentUploadCodes.FileHasMacros)]
    [TestCase("application/xml", DocumentUploadCodes.FileUnreadable)]
    public void Word_WhoseTypeIsTheDefaultOfItsExtension(string type, string? code)
    {
        var file = WordFile.Zip(
        [
            ("[Content_Types].xml", $"<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"XML\" ContentType=\"{type}\"/></Types>"),
            ("_rels/.rels", WordFile.Relationships(WordFile.Relationship("officeDocument", "/word/document.xml"))),
            ("word/document.xml", Document(WordFile.P("Kept")))
        ]);

        if (code == null)
        {
            Extract("a.docx", file).Content.Should().Be("Kept");

            return;
        }

        CodeOf("a.docx", file).Should().Be(code);
    }

    // Merged cells and a row that starts further right keep every value under its own heading.
    [Test]
    public void Word_ACellOverSeveralColumns_TakesThemAll()
    {
        var table = Table(
            Row(Cell("A") + Cell("B") + Cell("C"))
            + Row(Cell("X", "<w:gridSpan w:val=\"2\"/>") + Cell("Y"))
            + Row(Cell("Z"), "<w:gridBefore w:val=\"2\"/>")
            + Row(Cell("SENTINEL", $"<w:gridSpan w:val=\"2\"/><w:cellDel {Tracked}/>") + Cell("W")));

        Extract("a.docx", WordFile.Of(table)).Content.Should().Be("| A | B | C |\n| --- | --- | --- |\n| X |  | Y |\n|  |  | Z |\n|  |  | W |");
    }

    [Test]
    public void Word_ASpanOutOfBounds_AddsNoMoreThanWordsColumns()
    {
        var wide = Extract("a.docx", WordFile.Of(Table(Row(Cell("X", "<w:gridSpan w:val=\"2000000000\"/>") + Cell("Y")))));
        wide.Content.Split('\n')[0].Count(x => x == '|').Should().Be(65, "63 columns, and the cell after them");

        // Each row is small in the file and wide in the table.
        var many = string.Concat(Enumerable.Repeat(Row(Cell("x", "<w:gridSpan w:val=\"63\"/>")), 20_000));
        CodeOf("a.docx", WordFile.Of(Table(many)), 512 * 1024).Should().Be(DocumentUploadCodes.TextTooLarge);
    }

    // A style far down a long chain can be the one that hides, and reading the chain stays cheap.
    [Test]
    public void Word_AStyleHiddenByADistantBase_IsLeftOut()
    {
        const int length = 20_000;
        var styles = Style("paragraph", "S0", "<w:rPr><w:vanish/></w:rPr>")
            + string.Concat(Enumerable.Range(1, length).Select(x => Style("paragraph", $"S{x}", $"<w:basedOn w:val=\"S{x - 1}\"/>")));
        var body = string.Concat(Enumerable.Range(1, length).Select(x => WordFile.P("SENTINEL", $"<w:pStyle w:val=\"S{x}\"/>")));

        var read = Extract("a.docx", WordFile.Of(WordFile.P("Kept") + body, styles));

        read.Content.Should().Be("Kept");
        read.LeftOut.Should().Be(length);
    }

    [Test]
    public void Word_WithNothingLeftToRead_IsRefused()
    {
        CodeOf("a.docx", WordFile.Of("<w:p/>")).Should().Be(DocumentUploadCodes.NoText);
        CodeOf("a.docx", WordFile.Of("<w:p><w:r><w:drawing/></w:r></w:p>")).Should().Be(DocumentUploadCodes.NoText);
        CodeOf("a.docx", WordFile.Of("<w:p><w:r><w:rPr><w:vanish/></w:rPr><w:t>hidden</w:t></w:r></w:p>")).Should().Be(DocumentUploadCodes.NoText);
        CodeOf("a.docx", WordFile.Of(WordFile.P(" - . "))).Should().Be(DocumentUploadCodes.NoText);
    }

    [Test]
    public void Word_WithMacros_IsRefused()
    {
        var body = ("word/document.xml", $"<w:document xmlns:w=\"{WordFile.W}\"><w:body>{WordFile.P("x")}</w:body></w:document>");
        var macroType = WordFile.Zip([("[Content_Types].xml", WordFile.ContentTypes("application/vnd.ms-word.document.macroEnabled.main+xml")), body]);
        var macroPart = WordFile.Zip([("[Content_Types].xml", WordFile.ContentTypes("document.main+xml")), body, ("word/vbaProject.bin", "x")]);
        var renamed = WordFile.Zip([("[Content_Types].xml", WordFile.ContentTypes("document.main+xml", "<Override PartName=\"/word/x.bin\" ContentType=\"application/vnd.ms-office.vbaProject\"/>")), body]);

        CodeOf("a.docx", macroType).Should().Be(DocumentUploadCodes.FileHasMacros);
        CodeOf("a.docx", macroPart).Should().Be(DocumentUploadCodes.FileHasMacros);
        CodeOf("a.docx", renamed).Should().Be(DocumentUploadCodes.FileHasMacros);
    }

    [Test]
    public void Word_WithADtdOrAnExternalEntity_IsRefused_AndNothingIsRead()
    {
        var secret = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"{Guid.NewGuid():N}.txt");
        File.WriteAllText(secret, "sentinel-local-file");
        try
        {
            var document = $"<!DOCTYPE d [<!ENTITY e SYSTEM \"{new Uri(secret)}\">]><w:document xmlns:w=\"{WordFile.W}\"><w:body><w:p><w:r><w:t>&e;</w:t></w:r></w:p></w:body></w:document>";
            var file = WordFile.Zip([("[Content_Types].xml", WordFile.ContentTypes("document.main+xml")), ("_rels/.rels", WordFile.Relationships(WordFile.Relationship("officeDocument", "word/document.xml"))), ("word/document.xml", document)]);

            CodeOf("a.docx", file).Should().Be(DocumentUploadCodes.FileUnreadable);
        }
        finally
        {
            File.Delete(secret);
        }
    }

    // Links, linked images and a remote template are named by relationships of other types: none is followed, no other part
    // is opened. A broken part shows it.
    [Test]
    public void Word_OtherRelationshipsAndParts_AreNeverFollowed()
    {
        const string external = " TargetMode=\"External\"";
        var others = WordFile.Relationship("hyperlink", "https://example.com/x", external)
            + WordFile.Relationship("attachedTemplate", "file:///etc/hosts", external)
            + WordFile.Relationship("header", "header1.xml")
            + WordFile.Relationship("glossaryDocument", "glossary/document.xml");
        var file = WordFile.Zip(
        [
            ("[Content_Types].xml", WordFile.ContentTypes("document.main+xml")),
            .. WordFile.Relationships(extra: others),
            ("word/document.xml", Document(WordFile.P("Kept"))),
            ("word/styles.xml", Styles("")),
            ("word/numbering.xml", Numbering("")),
            ("word/header1.xml", "not xml <"),
            ("word/glossary/document.xml", "not xml <"),
            ("../../escape.txt", "x")
        ]);

        Extract("a.docx", file).Content.Should().Be("Kept");
    }

    // A glossary (building blocks) has styles and numbering of its own, of the same content types: the document's are the
    // ones its relationships name, wherever they lie.
    [TestCase("word/styles.xml", "styles.xml", "word/numbering.xml", "numbering.xml")]
    [TestCase("word/Other%20styles.xml", "/word/Other%20styles.xml", "lists/numbering.xml", "../lists/numbering.xml")]
    public void Word_StylesAndNumbering_AreTheDocumentsOwn_NotTheGlossarys(string styles, string stylesTarget, string numbering, string numberingTarget)
    {
        const string type = "application/vnd.openxmlformats-officedocument.wordprocessingml.";
        var types = "<Types>"
            + $"<Override PartName=\"/word/glossary/styles.xml\" ContentType=\"{type}styles+xml\"/>"
            + $"<Override PartName=\"/word/glossary/numbering.xml\" ContentType=\"{type}numbering+xml\"/>"
            + $"<Override PartName=\"/word/document.xml\" ContentType=\"{type}document.main+xml\"/>"
            + $"<Override PartName=\"/{styles}\" ContentType=\"{type}styles+xml\"/>"
            + $"<Override PartName=\"/{numbering}\" ContentType=\"{type}numbering+xml\"/>"
            + "</Types>";
        var file = WordFile.Zip(
        [
            ("[Content_Types].xml", types),
            .. WordFile.Relationships(stylesTarget, numberingTarget),
            ("word/glossary/styles.xml", Styles(Style("paragraph", "S", ""))),
            ("word/glossary/numbering.xml", Styles("")),
            ("word/document.xml", Document(WordFile.P("SENTINEL", "<w:pStyle w:val=\"S\"/>") + WordFile.P("Item", "<w:numPr><w:numId w:val=\"1\"/></w:numPr>"))),
            (styles, Styles(Style("paragraph", "S", Vanish))),
            (numbering, Numbering("<w:abstractNum w:abstractNumId=\"0\"><w:lvl w:ilvl=\"0\"><w:numFmt w:val=\"bullet\"/></w:lvl></w:abstractNum><w:num w:numId=\"1\"><w:abstractNumId w:val=\"0\"/></w:num>"))
        ]);

        var read = Extract("a.docx", file);

        read.Content.Should().Be("- Item");
        read.LeftOut.Should().Be(1);
    }

    // Whatever leaves in doubt which styles hide text refuses the file.
    [TestCaseSource(nameof(DoubtfulPackages))]
    public void Word_WhoseStylesCannotBeTold_IsRefused(string documentRelationships, string packageRelationships, bool stylesTwice)
    {
        var parts = new List<(string Name, string Content)>
        {
            ("[Content_Types].xml", WordFile.ContentTypes("document.main+xml")),
            ("_rels/.rels", packageRelationships),
            ("word/_rels/document.xml.rels", documentRelationships),
            ("word/document.xml", Document(WordFile.P("Kept"))),
            ("word/styles.xml", Styles(""))
        };
        if (stylesTwice)
        {
            parts.Add(("word/Styles.xml", Styles("")));
        }

        CodeOf("a.docx", WordFile.Zip(parts)).Should().Be(DocumentUploadCodes.FileUnreadable);
    }

    // A content type says what a part is meant to be, its first element what it is: comments are no body, and the wrong
    // styles say nothing of what is hidden.
    [TestCase("comments", "styles", "numbering", WordFile.W)]
    [TestCase("glossaryDocument", "styles", "numbering", WordFile.W)]
    [TestCase("document", "comments", "numbering", WordFile.W)]
    [TestCase("document", "styles", "comments", WordFile.W)]
    [TestCase("document", "styles", "numbering", "urn:other")]
    public void Word_WhosePartIsNotWhatItIsNamedFor_IsRefused(string body, string styles, string numbering, string ns)
    {
        var file = WordFile.Zip(
        [
            ("[Content_Types].xml", WordFile.ContentTypes("document.main+xml")),
            .. WordFile.Relationships(),
            ("word/document.xml", $"<w:{body} xmlns:w=\"{ns}\"><w:comment>{WordFile.P("SENTINEL")}</w:comment></w:{body}>"),
            ("word/styles.xml", $"<w:{styles} xmlns:w=\"{WordFile.W}\"/>"),
            ("word/numbering.xml", $"<w:{numbering} xmlns:w=\"{WordFile.W}\"/>")
        ]);

        CodeOf("a.docx", file).Should().Be(DocumentUploadCodes.FileUnreadable);
    }

    // A part's name may be written with its characters encoded; two types for one part leave its type in doubt.
    [TestCase("/word/d%6Fcument.xml", "application/xml", "")]
    [TestCase("/word/document.xml", "document.main+xml", "/word/%64ocument.xml")]
    public void Word_WhoseBodyIsNamedForAnotherType_IsRefused(string part, string type, string second)
    {
        const string main = "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml";
        var types = $"<Types><Default Extension=\"xml\" ContentType=\"{main}\"/>"
            + $"<Override PartName=\"{part}\" ContentType=\"{(type.StartsWith("document", StringComparison.Ordinal) ? main : type)}\"/>"
            + (second.Length == 0 ? string.Empty : $"<Override PartName=\"{second}\" ContentType=\"application/xml\"/>")
            + "</Types>";
        var file = WordFile.Zip([("[Content_Types].xml", types), .. WordFile.Relationships(), ("word/document.xml", Document(WordFile.P("SENTINEL"))), ("word/styles.xml", Styles("")), ("word/numbering.xml", Numbering(""))]);

        CodeOf("a.docx", file).Should().Be(DocumentUploadCodes.FileUnreadable);
    }

    // One name for a part wherever it is written: in a relationship, a content type or the archive. An encoded separator is
    // no separator, so a target with one names no part, and an entry or a type with one is not the document's.
    [TestCase("word%2Fdocument.xml", "word%2Fdocument.xml", null)]
    [TestCase("word%5Cdocument.xml", "word%5Cdocument.xml", null)]
    [TestCase("word/document.xml%00", "word/document.xml%00", null)]
    [TestCase("word/document.xml", "word%2Fdocument.xml", "Real")]
    [TestCase("word/d%6Fcument.xml", "word/x.xml", "Real")]
    [TestCase("word/m%C3%A4in.xml", "word/m\u00E4in.xml", "Other")]
    [TestCase("word/m\u00E4in.xml", "word/m%C3%A4in.xml", "Other")]
    [TestCase("word/m%C3%A4in.xml", "word/m%c3%a4in.xml", "Other")]
    public void Word_APartHasOneName_HoweverItIsWritten(string target, string entry, string? expected)
    {
        const string main = "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml";
        var types = $"<Types><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/word/document.xml\" ContentType=\"{main}\"/><Override PartName=\"/word/m%C3%A4in.xml\" ContentType=\"{main}\"/></Types>";
        var file = WordFile.Zip(
        [
            ("[Content_Types].xml", types),
            ("_rels/.rels", WordFile.Relationships(WordFile.Relationship("officeDocument", target))),
            ("word/document.xml", Document(WordFile.P("Real"))),
            (entry, Document(WordFile.P("Other")))
        ]);

        if (expected == null)
        {
            CodeOf("a.docx", file).Should().Be(DocumentUploadCodes.FileUnreadable);
            return;
        }

        Extract("a.docx", file).Content.Should().Be(expected);
    }

    [Test]
    public void Word_WithoutStyles_IsRead()
    {
        var file = WordFile.Zip(
        [
            ("[Content_Types].xml", WordFile.ContentTypes("document.main+xml")),
            ("_rels/.rels", WordFile.Relationships(WordFile.Relationship("officeDocument", "/word/document.xml"))),
            ("word/document.xml", Document(WordFile.P("Kept")))
        ]);

        Extract("a.docx", file).Content.Should().Be("Kept");
    }

    [Test]
    public void Word_ThatUnpacksTooLarge_IsRefused_InABoundedRead()
    {
        var block = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("<w:p></w:p>", 6_000)));
        var bomb = Bomb(x =>
        {
            for (var i = 0L; i <= WordDocumentPackage.MaxUnpackedBytes; i += block.Length)
            {
                x.Write(block);
            }
        });
        var oneNode = Bomb(x => x.Write(Encoding.UTF8.GetBytes($"<w:p a=\"{new string('a', (int)WordDocumentPackage.MaxNodeBytes + 200_000)}\"/>")));
        var deep = Bomb(x => x.Write(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("<w:sdt>", 100_000)))));
        var skippedDeep = Bomb(x => x.Write(Encoding.UTF8.GetBytes("<w:drawing>" + string.Concat(Enumerable.Repeat("<w:sdt>", 100_000)))));

        bomb.Length.Should().BeLessThan(2 * 1024 * 1024, "the file itself is small");
        foreach (var file in new[] { bomb, oneNode, deep, skippedDeep })
        {
            CodeOf("a.docx", file).Should().Be(DocumentUploadCodes.UnpackedTooLarge);
        }
    }

    [Test]
    public void Word_WithTooManyEntries_IsRefused()
    {
        var file = WordFile.Zip(Enumerable.Range(0, WordDocumentPackage.MaxEntries + 1).Select(x => ($"{x}", "")));

        CodeOf("a.docx", file).Should().Be(DocumentUploadCodes.UnpackedTooLarge);
    }

    // Bare directory headers under a directory that declares one entry: the archive reader would build an object for each.
    [Test]
    public void Word_WithManyBareEntryHeaders_IsRefusedBeforeTheArchiveIsOpened()
    {
        var header = new byte[46];
        "PK\u0001\u0002"u8.CopyTo(header);
        var end = new byte[22];
        "PK\u0005\u0006"u8.CopyTo(end);
        (end[8], end[10]) = (1, 1);
        BitConverter.TryWriteBytes(end.AsSpan(12), 100_000 * header.Length);
        BitConverter.TryWriteBytes(end.AsSpan(16), 4);
        byte[] file = [.. "PK\u0003\u0004"u8, .. Enumerable.Repeat(header, 100_000).SelectMany(x => x), .. end];

        var before = GC.GetAllocatedBytesForCurrentThread();
        CodeOf("a.docx", file).Should().Be(DocumentUploadCodes.UnpackedTooLarge);

        (GC.GetAllocatedBytesForCurrentThread() - before).Should().BeLessThan(1024 * 1024);
    }

    [Test]
    public void Word_LineBreaks_NeverStartMarkupOnANewLine()
    {
        const string outline = "<w:outlineLvl w:val=\"0\"/>";
        const string bullet = "<w:numPr><w:numId w:val=\"3\"/></w:numPr>";
        var broken = "<w:p><w:r><w:t>One</w:t><w:br/><w:t># two</w:t><w:br/><w:t> ```</w:t><w:cr/><w:t>~~~</w:t><w:br/><w:t>---</w:t><w:br/><w:t>===</w:t><w:br/><w:t>last</w:t></w:r></w:p>";

        Extract("a.docx", WordFile.Of(broken)).Content.Should().Be("One\n\\# two\n \\`\\`\\`\n\\~~~\n\\---\n\\===\nlast");
        Extract("a.docx", WordFile.Of(WordFile.P("A&#13;# b&#10;# c"))).Content.Should().Be("A # b # c");
        Extract("a.docx", WordFile.Of(WordFile.P("A&#13;# b", outline))).Content.Should().Be("# A # b");
        Extract("a.docx", WordFile.Of(WordFile.P("A&#13;# b", bullet))).Content.Should().EndWith(" A # b").And.NotContain("\n").And.NotContain("\r");
        Extract("a.docx", WordFile.Of($"<w:tbl><w:tr><w:tc>{WordFile.P("A&#13;| b")}</w:tc></w:tr></w:tbl>")).Content.Should().StartWith("| A \\| b |\n").And.NotContain("\r");
    }

    [Test]
    public void Word_StylesThatNameEachOther_DoNotLoop()
    {
        var styles = "<w:style w:styleId=\"A\"><w:basedOn w:val=\"B\"/></w:style><w:style w:styleId=\"B\"><w:basedOn w:val=\"A\"/></w:style>";

        Extract("a.docx", WordFile.Of(WordFile.P("Kept", "<w:pStyle w:val=\"A\"/>"), styles)).Content.Should().Be("Kept");
    }

    // Whichever style of the loop, or leading into it, is asked for first.
    [Test]
    public void Word_AHiddenStyleInALoop_HidesEveryStyleOfIt([Values("A", "B", "C", "D")] string first)
    {
        var styles = Style("paragraph", "A", "<w:basedOn w:val=\"B\"/>") + Style("paragraph", "B", "<w:basedOn w:val=\"C\"/>" + Vanish)
            + Style("paragraph", "C", "<w:basedOn w:val=\"A\"/>") + Style("paragraph", "D", "<w:basedOn w:val=\"C\"/>");
        var body = string.Concat(new[] { first, "A", "B", "C", "D" }.Select(x => WordFile.P("SENTINEL", $"<w:pStyle w:val=\"{x}\"/>")));

        var read = Extract("a.docx", WordFile.Of(WordFile.P("Kept") + body, styles));

        read.Content.Should().Be("Kept");
        read.LeftOut.Should().Be(5);
    }

    // One wide row and many short ones would fill the table's empty cells far beyond the file's own size.
    [Test]
    public void Word_ATableThatWritesMoreThanItHolds_StopsAtTheTextLimit()
    {
        var wide = $"<w:tr>{string.Concat(Enumerable.Repeat("<w:tc/>", 20_000))}<w:tc>{WordFile.P("x")}</w:tc></w:tr>";
        var narrow = string.Concat(Enumerable.Repeat($"<w:tr><w:tc>{WordFile.P("x")}</w:tc></w:tr>", 5_000));

        CodeOf("a.docx", WordFile.Of($"<w:tbl>{wide}{narrow}</w:tbl>")).Should().Be(DocumentUploadCodes.TextTooLarge);
    }

    [Test]
    public void TextOverTheLimit_IsRefusedWhole_NeverCut()
    {
        CodeOf("a.md", new string('a', 101), maxText: 100).Should().Be(DocumentUploadCodes.TextTooLarge);
        CodeOf("a.docx", WordFile.Of(WordFile.P(new string('a', 101))), maxText: 100).Should().Be(DocumentUploadCodes.TextTooLarge);
        CodeOf("a.docx", WordFile.Of(WordFile.P(new string('č', 51))), maxText: 100).Should().Be(DocumentUploadCodes.TextTooLarge, "the limit counts bytes");
        Extract("a.docx", WordFile.Of(WordFile.P(new string('a', 100))), maxText: 100).Content.Should().HaveLength(100);
    }

    // Every way of cutting a real file ends in text or a coded refusal, never in another exception.
    [Test]
    public void ADamagedWordFile_IsReadOrRefusedWithACode()
    {
        var file = WordFile.Of(string.Concat(Enumerable.Range(0, 50).Select(x => WordFile.P($"Paragraph {x}"))));
        var random = new Random(344);
        for (var i = 0; i < 400; i++)
        {
            var damaged = i % 2 == 0 ? file[..random.Next(4, file.Length)] : (byte[])file.Clone();
            for (var j = 0; j < 4; j++)
            {
                damaged[random.Next(4, damaged.Length)] = (byte)random.Next(256);
            }

            try
            {
                Extract("a.docx", damaged).Content.Should().NotBeEmpty();
            }
            catch (BeaconValidationException ex)
            {
                ex.Code.Should().NotBeNull();
            }
        }
    }

    [Test]
    public void ACancelledRead_Stops()
    {
        var read = () => UploadedDocumentExtractor.Extract("a.docx", WordFile.Of(WordFile.P("x")), MaxText, new CancellationToken(true));

        read.Should().Throw<OperationCanceledException>();
    }

    private const string Vanish = "<w:rPr><w:vanish/></w:rPr>";

    private const string Tracked = "w:id=\"7\" w:author=\"A\" w:date=\"2026-12-01T10:00:00Z\"";

    private static IEnumerable<TestCaseData> TextWordDoesNotShow()
    {
        var hidden = WordFile.P("SENTINEL");
        yield return Hidden("a derived style that says it shows, on a base that hides", WordFile.P("SENTINEL", "<w:pStyle w:val=\"D\"/>"), 1,
            Style("paragraph", "B", Vanish) + Style("paragraph", "D", "<w:basedOn w:val=\"B\"/><w:rPr><w:vanish w:val=\"0\"/></w:rPr>"));
        yield return Hidden("a paragraph style and a character style that both hide", "<w:p><w:pPr><w:pStyle w:val=\"B\"/></w:pPr><w:r><w:rPr><w:rStyle w:val=\"C\"/></w:rPr><w:t>SENTINEL</w:t></w:r></w:p>", 1,
            Style("paragraph", "B", Vanish) + Style("character", "C", Vanish));
        yield return Hidden("a paragraph style that hides under a character style that shows", "<w:p><w:pPr><w:pStyle w:val=\"B\"/></w:pPr><w:r><w:rPr><w:rStyle w:val=\"C\"/></w:rPr><w:t>SENTINEL</w:t></w:r></w:p>", 1,
            Style("paragraph", "B", Vanish) + Style("character", "C", "<w:rPr><w:vanish w:val=\"false\"/></w:rPr>"));
        yield return Hidden("a style that hides after its former formatting", WordFile.P("SENTINEL", "<w:pStyle w:val=\"D\"/>"), 1,
            Style("paragraph", "D", $"<w:rPr><w:rPrChange {Tracked}><w:rPr/></w:rPrChange><w:vanish/></w:rPr>"));
        yield return Hidden("a style defined twice, the second time hiding", WordFile.P("SENTINEL", "<w:pStyle w:val=\"D\"/>"), 1, Style("paragraph", "D", "") + Style("paragraph", "D", Vanish));
        yield return Hidden("a style defined twice, the second time on a base that hides", WordFile.P("SENTINEL", "<w:pStyle w:val=\"E\"/>"), 1,
            Style("paragraph", "D", "") + Style("paragraph", "E", "<w:basedOn w:val=\"D\"/>") + Style("paragraph", "D", "<w:basedOn w:val=\"B\"/>") + Style("paragraph", "B", Vanish));
        yield return Hidden("a table style that hides", Table(Row(Cell("SENTINEL")), "<w:tblStyle w:val=\"T\"/>"), 1, Style("table", "T", Vanish));
        yield return Hidden("a table style that hides its first row", Table(Row(Cell("SENTINEL")), "<w:tblStyle w:val=\"T\"/>"), 1, Style("table", "T", $"<w:tblStylePr w:type=\"firstRow\">{Vanish}</w:tblStylePr>"));
        yield return Hidden("the default table style", Table(Row(Cell("SENTINEL"))), 1, Style("table", "TableNormal", Vanish, true));
        yield return Hidden("a deleted run", $"<w:p><w:del {Tracked}><w:r><w:delText>SENTINEL</w:delText></w:r></w:del></w:p>", 1);
        yield return Hidden("a moved run", $"<w:p><w:moveFromRangeStart w:id=\"1\" w:name=\"m\"/><w:moveFrom {Tracked}><w:r><w:t>SENTINEL</w:t></w:r></w:moveFrom><w:moveFromRangeEnd w:id=\"1\"/></w:p>", 1);
        yield return Hidden("a deleted paragraph", $"<w:p><w:pPr><w:rPr><w:del {Tracked}/></w:rPr></w:pPr><w:del {Tracked}><w:r><w:delText>SENTINEL</w:delText></w:r></w:del></w:p>", 1);
        yield return Hidden("a run marked deleted in its properties", $"<w:p><w:r><w:rPr><w:del {Tracked}/></w:rPr><w:t>SENTINEL</w:t></w:r></w:p>", 1);
        yield return Hidden("a deleted row", Table(Row(Cell("SENTINEL"), $"<w:del {Tracked}/>")), 1);
        yield return Hidden("a hidden row", Table(Row(Cell("SENTINEL") + Cell("SENTINEL"), "<w:hidden/>")), 1);
        yield return Hidden("a deleted cell", Table(Row(Cell("a") + Cell("SENTINEL", $"<w:cellDel {Tracked}/>"))), 1);
        yield return Hidden("a cell merged into the one above", Table(Row(Cell("a", "<w:vMerge w:val=\"restart\"/>")) + Row(Cell("SENTINEL", "<w:vMerge/>"))), 1);
        yield return Hidden("a cell merged into the one before", Table(Row(Cell("a", "<w:hMerge w:val=\"restart\"/>") + Cell("SENTINEL", "<w:hMerge w:val=\"continue\"/>"))), 1);
        yield return Hidden("a cell merged by a tracked change", Table(Row(Cell("SENTINEL", $"<w:cellMerge {Tracked} w:vMerge=\"cont\"/>"))), 1);
        yield return Hidden("a deleted row of a table in a cell", Table(Row(Cell("a", inner: Table(Row(Cell("SENTINEL"), $"<w:del {Tracked}/>"))))), 1);
        yield return Hidden("a hidden row of a table in a cell", Table(Row(Cell("a", inner: Table(Row(Cell("SENTINEL"), "<w:hidden/>"))))), 1);
        yield return Hidden("a deleted cell of a table in a cell", Table(Row(Cell("a", inner: Table(Row(Cell("SENTINEL", $"<w:cellDel {Tracked}/>")))))), 1);
        yield return Hidden("a table in a deleted cell", Table(Row(Cell("b") + Cell("SENTINEL", $"<w:cellDel {Tracked}/>", Table(Row(Cell("SENTINEL")))))), 1);
        yield return Hidden("text in a field's code", $"<w:p>{Field("begin")}<w:r><w:instrText> IF </w:instrText></w:r>{Field("begin")}<w:r><w:instrText> MERGEFIELD Rate </w:instrText></w:r>{Field("separate")}<w:r><w:t>SENTINEL</w:t></w:r>{Field("end")}<w:r><w:instrText> = 1 \"a\" \"b\" </w:instrText></w:r>{Field("separate")}<w:r><w:t>shown</w:t></w:r>{Field("end")}</w:p>", 1);
        yield return Hidden("a phonetic guide in a hidden run", $"<w:p><w:r>{Vanish}<w:ruby><w:rt><w:r><w:t>SENTINEL</w:t></w:r></w:rt><w:rubyBase><w:r><w:t>SENTINEL</w:t></w:r></w:rubyBase></w:ruby><w:t>SENTINEL</w:t></w:r></w:p>", 3);
        yield return Hidden("a text box", "<w:p><w:r><mc:AlternateContent><mc:Choice Requires=\"wps\"><w:drawing><w:txbxContent><w:p><w:r><w:t>SENTINEL</w:t></w:r></w:p></w:txbxContent></w:drawing></mc:Choice><mc:Fallback><w:pict><w:txbxContent><w:p><w:r><w:t>SENTINEL</w:t></w:r></w:p></w:txbxContent></w:pict></mc:Fallback></mc:AlternateContent></w:r></w:p>", 1);
        yield return Hidden("a comment, a footnote and an endnote", "<w:p><w:commentRangeStart w:id=\"0\"/><w:r><w:t>shown</w:t></w:r><w:commentRangeEnd w:id=\"0\"/><w:r><w:commentReference w:id=\"0\"/></w:r><w:r><w:footnoteReference w:id=\"2\"/></w:r><w:r><w:endnoteReference w:id=\"2\"/></w:r></w:p>", 3);

        yield return Hidden("a content control's prompt", "<w:sdt><w:sdtPr><w:showingPlcHdr/></w:sdtPr><w:sdtContent><w:p><w:r><w:t>SENTINEL</w:t></w:r><w:r><w:t>SENTINEL</w:t></w:r></w:p></w:sdtContent></w:sdt>", 1);
        yield return Hidden("a prompt inside a filled content control", "<w:p><w:sdt><w:sdtPr/><w:sdtContent><w:sdt><w:sdtPr><w:showingPlcHdr/></w:sdtPr><w:sdtContent><w:r><w:t>SENTINEL</w:t></w:r></w:sdtContent></w:sdt><w:r><w:t>Filled</w:t></w:r></w:sdtContent></w:sdt></w:p>", 1);
        foreach (var name in new[] { "SET", "ASK", "TC", "XE", "RD", "TA", "PRIVATE", "NEXT", "NEXTIF", "SKIPIF", "ADVANCE", "PRINT" })
        {
            yield return Hidden($"the result of a {name} field", ComplexField($" {name} Rate \"5\" ", "SENTINEL"), 1);
        }

        yield return Hidden("a SET field in small letters, its code in two runs", $"<w:p>{Field("begin")}<w:r><w:instrText> s</w:instrText></w:r><w:r><w:instrText>et Rate 5</w:instrText></w:r>{Field("separate")}<w:r><w:t>SENTINEL</w:t></w:r>{Field("separate")}<w:r><w:t>SENTINEL</w:t></w:r>{Field("end")}</w:p>", 2);
        yield return Hidden("a SET field whose code is part ordinary text, with its space in a run of its own", $"<w:p>{Field("begin")}<w:r><w:t>SET</w:t></w:r><w:r><w:instrText xml:space=\"preserve\"> </w:instrText></w:r><w:r><w:instrText>Rate</w:instrText></w:r>{Field("separate")}<w:r><w:t>SENTINEL</w:t></w:r>{Field("end")}</w:p>", 2);
        yield return Hidden("a field inside a SET field's result", $"<w:p>{Field("begin")}<w:r><w:instrText>SET a</w:instrText></w:r>{Field("separate")}{Field("begin")}<w:r><w:instrText>DATE</w:instrText></w:r>{Field("separate")}<w:r><w:t>SENTINEL</w:t></w:r>{Field("end")}{Field("end")}<w:r><w:t>shown</w:t></w:r></w:p>", 1);
        yield return Hidden("a simple SET field", "<w:p><w:fldSimple w:instr=\" SET Rate 5 \"><w:r><w:t>SENTINEL</w:t></w:r></w:fldSimple><w:r><w:t>shown</w:t></w:r></w:p>", 1);
        yield return Hidden("the button of a MACROBUTTON field, which is its code", $"<w:p>{Field("begin")}<w:r><w:instrText>MACROBUTTON M SENTINEL</w:instrText></w:r>{Field("end")}</w:p>", 1);
        yield return Hidden("a symbol", "<w:p><w:r><w:t>a</w:t></w:r><w:r><w:sym w:font=\"Symbol\" w:char=\"F061\"/></w:r></w:p>", 1);
        yield return Hidden("symbols in a hidden run", $"<w:p><w:r>{Vanish}<w:sym w:font=\"Symbol\" w:char=\"F061\"/><w:t>SENTINEL</w:t></w:r></w:p>", 1);
        yield return Hidden("a legacy drop-down and check box", $"<w:p><w:r><w:fldChar w:fldCharType=\"begin\"><w:ffData><w:ddList><w:listEntry w:val=\"SENTINEL\"/></w:ddList></w:ffData></w:fldChar></w:r><w:r><w:instrText>FORMDROPDOWN</w:instrText></w:r>{Field("end")}<w:r><w:fldChar w:fldCharType=\"begin\"><w:ffData><w:checkBox><w:default w:val=\"0\"/></w:checkBox></w:ffData></w:fldChar></w:r>{Field("end")}</w:p>", 2);
        yield return Hidden("ink", "<w:p><w:r><w:contentPart/></w:r></w:p>", 1);

        // These hide everything that does not show itself.
        const string shown = "<w:p><w:r><w:rPr><w:vanish w:val=\"0\"/></w:rPr><w:t>Kept before Kept after</w:t></w:r></w:p>";
        yield return Hidden("the document defaults", shown + hidden, 3, $"<w:docDefaults><w:rPrDefault>{Vanish}</w:rPrDefault><w:pPrDefault/></w:docDefaults>");
        yield return Hidden("the default paragraph style", shown + hidden, 3, Style("paragraph", "Normal", Vanish, true));
        yield return Hidden("the first of two default paragraph styles", shown + hidden, 3, Style("paragraph", "A", Vanish, true) + Style("paragraph", "B", "", true));
        yield return Hidden("the second of two default paragraph styles", shown + hidden, 3, Style("paragraph", "A", "", true) + Style("paragraph", "B", Vanish, true));
        yield return Hidden("the default character style, for a style the document does not define", shown + "<w:p><w:r><w:rPr><w:rStyle w:val=\"Gone\"/></w:rPr><w:t>SENTINEL</w:t></w:r></w:p>", 3, Style("character", "DefaultParagraphFont", Vanish, true));

        // A default style applies without being named, so it does not need an id to hide.
        const string onBase = "<w:basedOn w:val=\"B\"/>";
        yield return Hidden("a default paragraph style without an id", shown + hidden, 3, Style("paragraph", null, Vanish, true));
        yield return Hidden("a default paragraph style without an id, based on one that hides", shown + hidden, 3, Style("paragraph", "B", Vanish) + Style("paragraph", null, onBase, true));
        yield return Hidden("a default paragraph style without an id that says it shows, on a base that hides", shown + hidden, 3,
            Style("paragraph", "B", Vanish) + Style("paragraph", null, onBase + "<w:rPr><w:vanish w:val=\"0\"/></w:rPr>", true));
        yield return Hidden("a default paragraph style without an id, for a style the document does not define", shown + WordFile.P("SENTINEL", "<w:pStyle w:val=\"Gone\"/>"), 3, Style("paragraph", null, Vanish, true));
        yield return Hidden("a default character style without an id", shown + hidden, 3, Style("character", null, Vanish, true));
        yield return Hidden("a default character style without an id, based on one that hides", shown + hidden, 3, Style("character", "B", Vanish) + Style("character", null, onBase, true));
        yield return Hidden("a default table style without an id", Table(Row(Cell("SENTINEL"))), 1, Style("table", null, Vanish, true));
        yield return Hidden("a default table style without an id, based on one that hides", Table(Row(Cell("SENTINEL"))), 1, Style("table", "B", Vanish) + Style("table", null, onBase, true));
        yield return Hidden("a default style without an id before one with an id that shows", shown + hidden, 3, Style("paragraph", null, Vanish, true) + Style("paragraph", "B", "", true));
        yield return Hidden("a default style without an id after one with an id that shows", shown + hidden, 3, Style("paragraph", "A", "", true) + Style("paragraph", null, Vanish, true));
        yield return Hidden("a default style with an id that hides, among ones without", shown + hidden, 3, Style("paragraph", null, "", true) + Style("paragraph", "A", Vanish, true) + Style("paragraph", null, "", true));
        yield return Hidden("the second of two default styles without an id", shown + hidden, 3, Style("paragraph", null, "", true) + Style("paragraph", null, Vanish, true));
        yield return Hidden("the first of two default styles without an id", shown + hidden, 3, Style("paragraph", null, Vanish, true) + Style("paragraph", null, "", true));
    }

    private static IEnumerable<TestCaseData> TextWordShows()
    {
        yield return Shown("the run's own formatting over its styles", "<w:p><w:pPr><w:pStyle w:val=\"B\"/></w:pPr><w:r><w:rPr><w:rStyle w:val=\"C\"/><w:vanish w:val=\"0\"/></w:rPr><w:t>Shown</w:t></w:r></w:p>", "Shown",
            Style("paragraph", "B", Vanish) + Style("character", "C", Vanish));
        yield return Shown("a default style another style takes the place of", WordFile.P("Shown", "<w:pStyle w:val=\"D\"/>"), "Shown", Style("paragraph", "Normal", Vanish, true) + Style("paragraph", "D", ""));
        yield return Shown("a default style without an id another style takes the place of", WordFile.P("Shown", "<w:pStyle w:val=\"D\"/>"), "Shown", Style("paragraph", null, Vanish, true) + Style("paragraph", "D", ""));
        yield return Shown("a style without an id that is not a default one: nothing names it", WordFile.P("Shown"), "Shown", Style("paragraph", null, Vanish) + Style("character", null, Vanish) + Style("table", null, Vanish));
        yield return Shown("a default style without an id of another type", WordFile.P("Shown"), "Shown", Style("table", null, Vanish, true));
        yield return Shown("a table of contents, whose page numbers only a web page hides", $"<w:p>{Field("begin")}<w:r><w:instrText> TOC CODE </w:instrText></w:r>{Field("separate")}<w:hyperlink w:anchor=\"_Toc1\"><w:r><w:t>Terms</w:t></w:r><w:r><w:rPr><w:webHidden/></w:rPr><w:tab/></w:r>{Field("begin")}<w:r><w:instrText> PAGEREF CODE </w:instrText></w:r>{Field("separate")}<w:r><w:rPr><w:webHidden/></w:rPr><w:t>3</w:t></w:r>{Field("end")}</w:hyperlink>{Field("end")}</w:p>", "Terms 3");
        yield return Shown("a field that has no code of its own to open", $"<w:p>{Field("separate")}{Field("end")}<w:r><w:t>Shown</w:t></w:r></w:p>", "Shown");
        yield return Shown("a simple field's result", "<w:p><w:fldSimple w:instr=\" DATE CODE \"><w:r><w:t>Shown</w:t></w:r></w:fldSimple></w:p>", "Shown");
        yield return Shown("a heading that runs into its paragraph: only its mark is hidden", "<w:p><w:pPr><w:rPr><w:vanish/><w:specVanish/></w:rPr></w:pPr><w:r><w:t>Shown</w:t></w:r></w:p>", "Shown");
        yield return Shown("a filled content control", "<w:sdt><w:sdtPr><w:showingPlcHdr w:val=\"0\"/><w:placeholder><w:docPart w:val=\"CODE\"/></w:placeholder></w:sdtPr><w:sdtContent><w:p><w:r><w:t>Shown</w:t></w:r></w:p></w:sdtContent></w:sdt>", "Shown");
        yield return Shown("a field whose name only starts like a hidden one", ComplexField(" SETTINGS CODE ", "Shown"), "Shown");
        yield return Shown("a field after a hidden one", "<w:p><w:fldSimple w:instr=\"SET a\"/><w:r><w:t>Shown</w:t></w:r></w:p>", "Shown");
        yield return Shown("a style whose former formatting hid", WordFile.P("Shown", "<w:pStyle w:val=\"D\"/>"), "Shown",
            Style("paragraph", "D", $"<w:pPr><w:pPrChange {Tracked}><w:pPr><w:numPr><w:numId w:val=\"1\"/></w:numPr></w:pPr></w:pPrChange></w:pPr><w:rPr><w:rPrChange {Tracked}>{Vanish}</w:rPrChange></w:rPr>"));
        yield return Shown("document defaults whose former formatting hid", WordFile.P("Shown"), "Shown",
            $"<w:docDefaults><w:rPrDefault><w:rPr><w:rPrChange {Tracked}>{Vanish}</w:rPrChange></w:rPr></w:rPrDefault></w:docDefaults>");
        yield return Shown("the first alternative only", Alternatives("<mc:Choice Requires=\"w14\"><w:t>Shown</w:t></mc:Choice><mc:Choice Requires=\"w15\"><w:t>CODE</w:t></mc:Choice><mc:Fallback><w:t>CODE</w:t></mc:Fallback>"), "Shown");
        yield return Shown("the fallback of no alternative", Alternatives("<mc:Fallback><w:t>Shown</w:t></mc:Fallback>"), "Shown");
        yield return Shown("alternatives inside an alternative", Alternatives($"<mc:Choice Requires=\"w14\"><mc:AlternateContent><mc:Choice Requires=\"w14\"><w:t>Shown</w:t></mc:Choice><mc:Fallback><w:t>CODE</w:t></mc:Fallback></mc:AlternateContent></mc:Choice><mc:Fallback><w:t>CODE</w:t></mc:Fallback>"), "Shown");
        yield return Shown("a tab to a set position", "<w:p><w:r><w:t>Shown</w:t><w:ptab w:alignment=\"right\" w:relativeTo=\"margin\" w:leader=\"none\"/><w:t>here</w:t></w:r></w:p>", "Shown here");
        yield return Shown("text under a collapsed heading", "<w:p><w:pPr><w:outlineLvl w:val=\"0\"/><w15:collapsed xmlns:w15=\"http://schemas.microsoft.com/office/word/2012/wordml\"/></w:pPr><w:r><w:t>Heading</w:t></w:r></w:p>" + WordFile.P("Shown"), "Shown");
        yield return Shown("inserted and moved text", $"<w:p><w:ins {Tracked}><w:r><w:t>Shown</w:t></w:r></w:ins><w:moveTo {Tracked}><w:r><w:t> here</w:t></w:r></w:moveTo></w:p>", "Shown here");
        yield return Shown("a cell others are merged into", Table(Row(Cell("Shown", "<w:vMerge w:val=\"restart\"/>")) + Row(Cell("", "<w:vMerge/>"))), "Shown");
        yield return Shown("what a property was before a change", "<w:p><w:r><w:rPr><w:rPrChange><w:rPr><w:vanish/></w:rPr></w:rPrChange></w:rPr><w:t>Shown</w:t></w:r></w:p>", "Shown");
    }

    // Outside the basic plane a letter is two characters, neither of which is a letter.
    [TestCase("a.md")]
    [TestCase("a.docx")]
    [TestCase("a.docx", true)]
    public void AFileOfRareLettersOnly_HasText(string name, bool inTable = false)
    {
        const string letter = "\U00020000";
        var body = inTable ? Table(Row(Cell(letter))) : WordFile.P(letter);
        var file = name.EndsWith(".md", StringComparison.Ordinal) ? Encoding.UTF8.GetBytes(letter) : WordFile.Of(body);

        Extract(name, file).Content.Should().Contain(letter);
    }

    // A paragraph that names no style, or one the document does not define, takes the document's default one.
    [TestCase("")]
    [TestCase("<w:pStyle w:val=\"Gone\"/>")]
    public void Word_TheDefaultParagraphStyle_GivesHeadingsAndLists(string style)
    {
        var heading = WordFile.Of(WordFile.P("Terms", style), Style("paragraph", "Normal", "<w:pPr><w:outlineLvl w:val=\"1\"/></w:pPr>", true));
        var list = WordFile.Of(WordFile.P("Item", style) + WordFile.P("Text", "<w:pStyle w:val=\"D\"/>"), Style("paragraph", "Normal", "<w:pPr><w:numPr><w:numId w:val=\"3\"/></w:numPr></w:pPr>", true) + Style("paragraph", "D", ""));

        var read = Extract("a.docx", heading);
        (read.Title, read.Content).Should().Be(("Terms", "## Terms"));
        Extract("a.docx", list).Content.Should().Be("1. Item\n\nText", "another style takes its place");
    }

    // A default style needs no id to apply: nothing has to name it.
    [Test]
    public void Word_ADefaultStyleWithoutAnId_GivesHeadingsListsAndSymbolFonts()
    {
        const string icons = "<w:rPr><w:rFonts w:ascii=\"Wingdings\" w:hAnsi=\"Wingdings\"/></w:rPr>";
        var heading = WordFile.Of(WordFile.P("Terms"), Style("paragraph", null, "<w:pPr><w:outlineLvl w:val=\"1\"/></w:pPr>", true));
        var list = WordFile.Of(WordFile.P("Item") + WordFile.P("Text", "<w:pStyle w:val=\"D\"/>"), Style("paragraph", null, "<w:pPr><w:numPr><w:numId w:val=\"3\"/></w:numPr></w:pPr>", true) + Style("paragraph", "D", ""));
        var symbols = WordFile.Of(WordFile.P("J") + WordFile.P("Text", "<w:pStyle w:val=\"D\"/>"), Style("paragraph", null, icons, true) + Style("paragraph", "D", ""));
        var inherited = WordFile.Of(WordFile.P("J") + WordFile.P("Text", "<w:pStyle w:val=\"D\"/>"), Style("paragraph", "B", icons) + Style("paragraph", null, "<w:basedOn w:val=\"B\"/>", true) + Style("paragraph", "D", ""));

        var read = Extract("a.docx", heading);
        (read.Title, read.Content).Should().Be(("Terms", "## Terms"));
        Extract("a.docx", list).Content.Should().Be("1. Item\n\nText", "another style takes its place");
        foreach (var file in new[] { symbols, inherited })
        {
            var left = Extract("a.docx", file);
            (left.Content, left.LeftOut).Should().Be(("Text", 1), "a letter in a font of pictures is not that letter");
        }
    }

    // What the author typed is text wherever it stands; "https://a.b/_x" and "snake_case" need nothing.
    [TestCase("Use List<string> here", "Use List\\<string> here")]
    [TestCase("![logo](https://example.com/a.png)", "![logo\\](https://example.com/a.png)")]
    [TestCase("[site](https://example.com) and [x]: https://example.com", "[site\\](https://example.com) and [x\\]: https://example.com")]
    [TestCase("<img src=https://example.com/a.png>", "\\<img src=https://example.com/a.png>")]
    [TestCase("*all* __init__ ~~gone~~ `code`", "\\*all\\* \\_\\_init\\_\\_ \\~\\~gone\\~\\~ \\`code\\`")]
    [TestCase("&copy; stays, R&D; and a & b", "\\&copy; stays, R\\&D; and a & b")]
    [TestCase("C:\\_new\\dir \\\\host\\", "C:\\\\\\_new\\dir \\\\\\host\\\\")]
    [TestCase("snake_case, 2 * 3 < 7, [1] and https://a.b/_x/*y~z?a=1&b=2", "snake_case, 2 * 3 < 7, [1] and https://a.b/_x/*y~z?a=1&b=2")]
    public void Word_MarkupTheAuthorTyped_StaysText(string text, string expected)
    {
        var typed = System.Security.SecurityElement.Escape(text);

        ContentOf(WordFile.P(typed)).Should().Be(expected);
        ContentOf(WordFile.P(typed, "<w:outlineLvl w:val=\"0\"/>")).Should().Be($"# {expected}");
        ContentOf(WordFile.P(typed, "<w:numPr><w:numId w:val=\"3\"/></w:numPr>")).Should().Be($"1. {expected}");
        ContentOf(Table(Row(Cell(typed)))).Should().Be($"| {expected} |\n| --- |");
        Extract("a.docx", WordFile.Of(WordFile.P(typed, "<w:outlineLvl w:val=\"0\"/>"))).Title.Should().Be(text.Trim(), "a title is not Markdown");
    }

    [TestCase("3. Third", "3\\. Third")]
    [TestCase("2) Second", "2\\) Second")]
    [TestCase("2026. was", "2026\\. was")]
    [TestCase("1.5 percent", "1.5 percent")]
    [TestCase("- dash", "\\- dash")]
    [TestCase("+ plus", "\\+ plus")]
    [TestCase("> quote", "\\> quote")]
    [TestCase("#hashtag", "#hashtag")]
    [TestCase("### x", "\\### x")]
    [TestCase("| --- | --- |", "\\| --- | --- |")]
    [TestCase("___", "\\___")]
    public void Word_WhatWouldOpenABlock_StaysText_AlsoInAListItem(string text, string expected)
    {
        var typed = System.Security.SecurityElement.Escape(text);

        ContentOf(WordFile.P("a") + WordFile.P(typed)).Should().Be($"a\n\n{expected}");
        ContentOf(WordFile.P($"a</w:t><w:br/><w:t>{typed}")).Should().Be($"a\n{expected}");
        ContentOf(WordFile.P($"a {typed}", "<w:numPr><w:numId w:val=\"3\"/></w:numPr>") + WordFile.P(typed, "<w:numPr><w:numId w:val=\"3\"/></w:numPr>")).Should().EndWith($"\n1. {expected}");
    }

    [Test]
    public void Word_AnIndentAfterALineBreak_IsKept_ButNeverMakesCode()
    {
        ContentOf(WordFile.P("if (a) {</w:t><w:br/><w:t xml:space=\"preserve\">    b();</w:t><w:br/><w:br/><w:t xml:space=\"preserve\">      c();"))
            .Should().Be("if (a) {\n    b();\n\n   c();");
    }

    [Test]
    public void Word_ACheckBoxInAListAndNumberSignsAfterAHeading_StayText()
    {
        ContentOf(WordFile.P("[x] done", "<w:numPr><w:numId w:val=\"3\"/></w:numPr>")).Should().Be("1. \\[x] done");
        ContentOf(WordFile.P("Part #", "<w:outlineLvl w:val=\"0\"/>")).Should().Be("# Part \\#");
        ContentOf(WordFile.P("C#", "<w:outlineLvl w:val=\"0\"/>")).Should().Be("# C#");
        ContentOf(Table(Row(Cell("a\\|b")))).Should().Be("| a\\\\\\|b |\n| --- |");
    }

    private static string ContentOf(string body) => Extract("a.docx", WordFile.Of(body)).Content;

    private static TestCaseData Hidden(string name, string body, int leftOut, string styles = "")
        => new TestCaseData(body, styles, leftOut).SetArgDisplayNames(name);

    private static TestCaseData Shown(string name, string body, string expected, string styles = "")
        => new TestCaseData(body, styles, expected).SetArgDisplayNames(name);

    private static string Style(string type, string? id, string content, bool isDefault = false)
        => $"<w:style w:type=\"{type}\"{(isDefault ? " w:default=\"1\"" : "")}{(id != null ? $" w:styleId=\"{id}\"" : "")}><w:name w:val=\"{id ?? "Unnamed"}\"/>{content}</w:style>";

    private static string Table(string rows, string properties = "") => $"<w:tbl><w:tblPr>{properties}</w:tblPr><w:tblGrid><w:gridCol w:w=\"100\"/></w:tblGrid>{rows}</w:tbl>";

    private static string Row(string cells, string properties = "") => $"<w:tr><w:trPr>{properties}</w:trPr>{cells}</w:tr>";

    private static string Cell(string text, string properties = "", string inner = "") => $"<w:tc><w:tcPr><w:tcW w:w=\"100\" w:type=\"dxa\"/>{properties}</w:tcPr>{inner}{WordFile.P(text)}</w:tc>";

    private static string Field(string type) => $"<w:r><w:fldChar w:fldCharType=\"{type}\"/></w:r>";

    private static string ComplexField(string code, string result)
        => $"<w:p>{Field("begin")}<w:r><w:instrText>{code}</w:instrText></w:r>{Field("separate")}<w:r><w:t>{result}</w:t></w:r>{Field("end")}</w:p>";

    private static string Alternatives(string alternatives) => $"<w:p><w:r><mc:AlternateContent>{alternatives}</mc:AlternateContent></w:r></w:p>";

    private static string Document(string body) => $"<w:document xmlns:w=\"{WordFile.W}\"><w:body>{body}</w:body></w:document>";

    private static string Styles(string content) => $"<w:styles xmlns:w=\"{WordFile.W}\">{content}</w:styles>";

    private static string Numbering(string content) => $"<w:numbering xmlns:w=\"{WordFile.W}\">{content}</w:numbering>";

    private static IEnumerable<TestCaseData> DoubtfulPackages()
    {
        const string external = " TargetMode=\"External\"";
        var styles = WordFile.Relationship("styles", "styles.xml");
        var package = WordFile.Relationships(WordFile.Relationship("officeDocument", "word/document.xml"));
        yield return Doubtful("two styles parts", styles + styles, package);
        yield return Doubtful("styles outside the file", WordFile.Relationship("styles", "https://example.com/styles.xml", external), package);
        yield return Doubtful("styles outside the file that do not say so", WordFile.Relationship("styles", "https://example.com/word/styles.xml"), package);
        yield return Doubtful("styles that are not there", WordFile.Relationship("styles", "gone.xml"), package);
        yield return Doubtful("two parts under the styles' name", styles, package, true);
        yield return Doubtful("no document", styles, WordFile.Relationships(""));
        yield return Doubtful("a document of another type", styles, WordFile.Relationships(WordFile.Relationship("officeDocument", "word/styles.xml")));
    }

    private static TestCaseData Doubtful(string name, string document, string package, bool stylesTwice = false)
        => new TestCaseData(WordFile.Relationships(document), package, stylesTwice).SetArgDisplayNames(name);

    private static byte[] Bomb(Action<Stream> body)
    {
        return WordFile.Zip(
        [
            ("[Content_Types].xml", x => x.Write(Encoding.UTF8.GetBytes(WordFile.ContentTypes("document.main+xml")))),
            ("_rels/.rels", x => x.Write(Encoding.UTF8.GetBytes(WordFile.Relationships(WordFile.Relationship("officeDocument", "word/document.xml"))))),
            ("word/document.xml", x =>
            {
                x.Write(Encoding.UTF8.GetBytes($"<w:document xmlns:w=\"{WordFile.W}\"><w:body>"));
                body(x);
            })
        ]);
    }

    private static ExtractedDocument Extract(string fileName, string text) => Extract(fileName, Encoding.UTF8.GetBytes(text));

    private static ExtractedDocument Extract(string fileName, byte[] file, int maxText = MaxText)
        => UploadedDocumentExtractor.Extract(fileName, file, maxText, CancellationToken.None);

    private static string? CodeOf(string fileName, string text, int maxText) => CodeOf(fileName, Encoding.UTF8.GetBytes(text), maxText);

    private static string? CodeOf(string fileName, byte[] file, int maxText = MaxText)
    {
        var read = () => Extract(fileName, file, maxText);

        return read.Should().Throw<BeaconValidationException>().Which.Code;
    }
}
