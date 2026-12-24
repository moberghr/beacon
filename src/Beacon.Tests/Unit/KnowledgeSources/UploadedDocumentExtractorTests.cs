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
        var numbering = "<w:abstractNum w:abstractNumId=\"0\"><w:lvl w:ilvl=\"0\"><w:numFmt w:val=\"decimal\"/></w:lvl><w:lvl w:ilvl=\"1\"><w:numFmt w:val=\"bullet\"/></w:lvl></w:abstractNum>"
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
            var file = WordFile.Zip([("[Content_Types].xml", WordFile.ContentTypes("document.main+xml")), ("word/document.xml", document)]);

            CodeOf("a.docx", file).Should().Be(DocumentUploadCodes.FileUnreadable);
        }
        finally
        {
            File.Delete(secret);
        }
    }

    // Links, linked images and a remote template live in relationships, which are never opened: a broken part shows it.
    [Test]
    public void Word_RelationshipsAndOtherParts_AreNeverRead()
    {
        var file = WordFile.Zip(
        [
            ("[Content_Types].xml", WordFile.ContentTypes("document.main+xml")),
            ("word/document.xml", $"<w:document xmlns:w=\"{WordFile.W}\"><w:body>{WordFile.P("Kept")}</w:body></w:document>"),
            ("word/_rels/document.xml.rels", "not xml <"),
            ("word/header1.xml", "not xml <"),
            ("../../escape.txt", "x")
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

        Extract("a.docx", WordFile.Of(broken)).Content.Should().Be("One\n\\# two\n\\```\n\\~~~\n\\---\n\\===\nlast");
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

    private static byte[] Bomb(Action<Stream> body)
    {
        return WordFile.Zip(
        [
            ("[Content_Types].xml", x => x.Write(Encoding.UTF8.GetBytes(WordFile.ContentTypes("document.main+xml")))),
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
