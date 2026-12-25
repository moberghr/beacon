using System.IO.Compression;
using System.Text.RegularExpressions;
using Beacon.Core.KnowledgeSources.Uploads;
using FluentAssertions;
using NUnit.Framework;

namespace Beacon.Tests.Unit.KnowledgeSources;

/// <summary>
/// Reads the Word files in <c>WordFiles</c>, which other programs wrote (its README says how): what they really put in a
/// file is not always what a test written by hand expects. Text named SECRET is in the file and not on its pages.
/// </summary>
[TestFixture]
public class SavedWordFileTests
{
    [TestCase("hidden-text", 5, "# Refund policy\n\nShown before and after.\n\nKept  here.\n\nshown by its own format")]
    [TestCase("tracked-text", 3, "# Terms\n\nThe fee is ten euros due.\n\nAlpha stays.\n\nOmega stays.\n\nMoved line.\n\nEnd.")]
    [TestCase("fields", 1, "# Fields\n\nBefore set after set.\n\nBefore ask ASKVALUE after ask.\n\nPage 1 of the text.\n\nSee the site.")]
    [TestCase("content-controls", 1, "# Form\n\nName:\n\nCity: Zagreb")]
    [TestCase("notes-and-boxes", 5, "# Notes\n\nWith a footnote, an endnote and a comment.\n\nBeside a box.\n\nEnd.")]
    [TestCase("building-blocks", 0, "The body. Saved again.")]
    [TestCase("merged-cells", 0, "# Merged\n\n| A | B | C |\n| --- | --- | --- |\n| wide |  | right |\n| tall | b3 | c3 |\n|  | b4 | c4 |")]
    [TestCase("headings-and-lists", 0, "# Guide\n\n# Steps\n\n## Details\n\n- bullet one\n- bullet two\n1. step one\n1. step two\n\nBold word here.")]
    [TestCase("open-xml-sdk", 1, "# Invoice\n\nDue in ten days.\n\n| Item | Price |\n| --- | --- |\n| Desk | 40 |")]
    public void AFileAnotherProgramSaved_ReadsAsItsPagesShow(string name, int leftOut, string content)
    {
        var read = Read(name);

        read.Content.Should().Be(content);
        read.LeftOut.Should().Be(leftOut);
    }

    // The deleted column is counted by cell, the deleted row once.
    [Test]
    public void ATableWithADeletedRowAndColumn_KeepsTheOtherCellsInTheirColumns()
    {
        var read = Read("tracked-table");

        read.Content.Should().Be("# Rates\n\n| Name |  | Rate |\n| --- | --- | --- |\n| One |  | 1 |\n| Two |  | 2 |");
        read.LeftOut.Should().Be(6);
    }

    // So that a file made again without what it is for does not pass.
    [TestCase("hidden-text", 5, "<w:vanish/>", "w:val=\"HiddenChild\"", "w:val=\"HiddenCharacters\"", "<w:vanish w:val=\"false\"/>")]
    [TestCase("tracked-text", 2, "<w:del ", "<w:ins ", "<w:moveFrom ", "<w:moveTo ")]
    [TestCase("tracked-table", 5, "<w:trPr><w:del ", "<w:cellDel ")]
    [TestCase("merged-cells", 0, "<w:gridSpan w:val=\"2\"/>", "<w:vMerge w:val=\"continue\"/>")]
    [TestCase("fields", 2, " SET Rate ", " ASK ", " REF ")]
    [TestCase("content-controls", 0, "<w:showingPlcHdr/>")]
    [TestCase("notes-and-boxes", 5, "<w:footnoteReference ", "<w:endnoteReference ", "<w:commentReference ", "<mc:AlternateContent>", "<w:txbxContent>")]
    [TestCase("building-blocks", 1, "<w:glossaryDocument ", "<w:vanish/>")]
    [TestCase("open-xml-sdk", 1, "<Default Extension=\"xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\" />")]
    public void TheFile_HoldsWhatItIsFor_AndItsSecretsStayOut(string name, int secrets, params string[] markup)
    {
        var parts = Parts(name);

        parts.Should().ContainAll(markup);
        Regex.Matches(parts, "SECRET[A-Z0-9]+", RegexOptions.None, TimeSpan.FromSeconds(5))
            .Select(x => x.Value)
            .Distinct()
            .Count()
            .Should().BeGreaterThanOrEqualTo(secrets);
        Read(name).Content.Should().NotContain("SECRET");
    }

    private static ExtractedDocument Read(string name)
        => UploadedDocumentExtractor.Extract($"{name}.docx", File.ReadAllBytes(PathOf(name)), 512 * 1024, CancellationToken.None);

    private static string Parts(string name)
    {
        using var file = ZipFile.OpenRead(PathOf(name));

        return string.Concat(file.Entries.Select(x =>
        {
            using var reader = new StreamReader(x.Open());

            return reader.ReadToEnd();
        }));
    }

    private static string PathOf(string name)
        => Path.Combine(TestContext.CurrentContext.TestDirectory, "Unit", "KnowledgeSources", "WordFiles", $"{name}.docx");
}
