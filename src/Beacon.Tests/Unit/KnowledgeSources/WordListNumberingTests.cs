using System.Diagnostics;
using System.Text.RegularExpressions;
using Beacon.Core.KnowledgeSources.Uploads;
using Beacon.Tests.Common;
using FluentAssertions;
using NUnit.Framework;

namespace Beacon.Tests.Unit.KnowledgeSources;

/// <summary>
/// The list markers of an uploaded Word document: start values, restarts and a numbering instance's own level formats, and
/// that numbering nobody could have saved in Word is read within bounds, as a list without numbering is.
/// </summary>
[TestFixture]
public class WordListNumberingTests
{
    private const string Decimal = "<w:start w:val=\"1\"/><w:numFmt w:val=\"decimal\"/>";

    [Test]
    public void AList_StartsAtItsStartValue()
    {
        var numbering = Definition("0", Level(0, "<w:start w:val=\"5\"/><w:numFmt w:val=\"decimal\"/>")) + Instance("1", "0");

        ContentOf(Item("Five", "1") + Item("Six", "1"), numbering).Should().Be("5. Five\n6. Six");
    }

    [Test]
    public void AnInstancesStartOverride_GoesBeforeTheDefinitionsStart()
    {
        var numbering = Definition("0", Level(0, Decimal))
            + Instance("1", "0", StartOverride(0, "7"))
            + Instance("2", "0", $"<w:lvlOverride w:ilvl=\"0\">{Level(0, "<w:start w:val=\"3\"/>")}</w:lvlOverride>");

        ContentOf(Item("Seven", "1") + Item("Eight", "1"), numbering).Should().Be("7. Seven\n8. Eight");
        ContentOf(Item("Three", "2"), numbering).Should().Be("3. Three");
    }

    // Markdown numbers a list from its first item, so a list that starts again must be another list: its numbers end in the
    // other character, which is what makes it one.
    [Test]
    public void AnInstanceThatRestarts_BecomesAListOfItsOwn()
    {
        var numbering = Definition("0", Level(0, Decimal))
            + Instance("1", "0")
            + Instance("2", "0", StartOverride(0, "1"))
            + Instance("3", "0", StartOverride(0, "1"));

        ContentOf(Item("a", "1") + Item("b", "1") + Item("c", "2") + Item("d", "2") + Item("e", "3"), numbering)
            .Should().Be("1. a\n2. b\n1) c\n2) d\n1. e");
    }

    [Test]
    public void InstancesOfOneDefinition_CountOnTogether_AndThoseOfAnother_FromTheirOwnStart()
    {
        var numbering = Definition("0", Level(0, Decimal)) + Definition("9", Level(0, Decimal)) + Instance("1", "0") + Instance("2", "0") + Instance("3", "9");

        ContentOf(Item("a", "1") + Item("b", "2") + Item("c", "3") + Item("d", "1"), numbering).Should().Be("1. a\n2. b\n1) c\n\n3. d");
    }

    [Test]
    public void AListThatGoesOnAfterOtherText_KeepsItsNumber()
    {
        var numbering = Definition("0", Level(0, Decimal)) + Instance("1", "0");

        ContentOf(Item("a", "1") + Item("b", "1") + WordFile.P("Between") + Item("c", "1"), numbering).Should().Be("1. a\n2. b\n\nBetween\n\n3. c");
    }

    [Test]
    public void ALevel_StartsAgainAfterALowerOne_UnlessItSaysOtherwise()
    {
        var restarting = Definition("0", Level(0, Decimal) + Level(1, Decimal)) + Instance("1", "0");
        var counting = Definition("0", Level(0, Decimal) + Level(1, Decimal + "<w:lvlRestart w:val=\"0\"/>")) + Instance("1", "0");
        var body = Item("a", "1") + Item("x", "1", 1) + Item("y", "1", 1) + Item("b", "1") + Item("z", "1", 1);

        ContentOf(body, restarting).Should().Be("1. a\n    1. x\n    2. y\n2. b\n    1. z");
        ContentOf(body, counting).Should().Be("1. a\n    1. x\n    2. y\n2. b\n\n    3. z");
    }

    [Test]
    public void ALevelRestart_NamesTheLevelItStartsAgainAfter()
    {
        var numbering = Definition("0", Level(0, Decimal) + Level(1, Decimal) + Level(2, Decimal + "<w:lvlRestart w:val=\"1\"/>")) + Instance("1", "0");
        var body = Item("a", "1") + Item("x", "1", 1) + Item("deep", "1", 2) + Item("y", "1", 1) + Item("deeper", "1", 2) + Item("b", "1") + Item("z", "1", 1) + Item("first", "1", 2);

        ContentOf(body, numbering).Should().Be("1. a\n    1. x\n        1. deep\n    2. y\n\n        2. deeper\n2. b\n    1. z\n        1. first");
    }

    [Test]
    public void AnInstancesLevelFormat_GoesBeforeTheDefinitions()
    {
        var bullet = $"<w:lvlOverride w:ilvl=\"0\">{Level(0, "<w:numFmt w:val=\"bullet\"/>")}</w:lvlOverride>";
        var numbered = $"<w:lvlOverride w:ilvl=\"0\">{Level(0, "<w:start w:val=\"4\"/><w:numFmt w:val=\"decimal\"/>")}</w:lvlOverride>";
        var numbering = Definition("0", Level(0, Decimal))
            + Definition("9", Level(0, "<w:start w:val=\"1\"/><w:numFmt w:val=\"bullet\"/>"))
            + Instance("1", "0", bullet)
            + Instance("2", "0")
            + Instance("3", "9", numbered)
            + Instance("4", "9");

        ContentOf(Item("a", "1") + Item("b", "1"), numbering).Should().Be("- a\n- b");
        ContentOf(Item("a", "2"), numbering).Should().Be("1. a", "the override is the other instance's");
        ContentOf(Item("a", "3") + Item("b", "3"), numbering).Should().Be("4. a\n5. b");
        ContentOf(Item("a", "4"), numbering).Should().Be("- a");
    }

    // The level the override names counts, whatever the level in it says of itself, and an override of another level
    // changes nothing of this one.
    [Test]
    public void ALevelOverride_AppliesToTheLevelItNames()
    {
        var numbering = Definition("0", Level(0, Decimal) + Level(1, Decimal))
            + Instance("1", "0", $"<w:lvlOverride w:ilvl=\"1\"><w:startOverride w:val=\"8\"/>{Level(0, "<w:numFmt w:val=\"bullet\"/>")}</w:lvlOverride>");

        ContentOf(Item("a", "1") + Item("x", "1", 1), numbering).Should().Be("1. a\n    - x");
    }

    // What Word does not show is not counted, and never written: a hidden paragraph, mark and all.
    [Test]
    public void AHiddenListParagraph_IsNeitherWrittenNorCounted()
    {
        const string hiddenRun = "<w:r><w:rPr><w:vanish/></w:rPr><w:t>SECRET</w:t></w:r>";
        var numbering = Definition("0", Level(0, Decimal)) + Instance("1", "0");
        var hidden = $"<w:p><w:pPr>{NumPr("1", 0)}<w:rPr><w:vanish/></w:rPr></w:pPr>{hiddenRun}</w:p>";
        var hiddenText = $"<w:p><w:pPr>{NumPr("1", 0)}</w:pPr>{hiddenRun}</w:p>";

        var gone = UploadedDocumentExtractor.Extract("a.docx", WordFile.Of(Item("a", "1") + hidden + Item("b", "1"), numbering: numbering), 4096, CancellationToken.None);

        gone.Content.Should().Be("1. a\n2. b");
        gone.LeftOut.Should().Be(1);

        // Its number stands in Word, before nothing: the next item is the third.
        ContentOf(Item("a", "1") + hiddenText + Item("b", "1"), numbering).Should().Be("1. a\n\n3) b");
        ContentOf(Item("a", "1") + $"<w:p><w:pPr>{NumPr("1", 0)}</w:pPr></w:p>" + Item("b", "1"), numbering).Should().Be("1. a\n\n3) b");
    }

    [Test]
    public void ListParagraphsWrittenAsSomethingElse_AreCounted()
    {
        var numbering = Definition("0", Level(0, Decimal)) + Instance("1", "0");
        var heading = WordFile.P("Head", "<w:outlineLvl w:val=\"0\"/>" + NumPr("1", 0));
        var table = $"<w:tbl><w:tr><w:tc>{Item("cell", "1")}</w:tc></w:tr></w:tbl>";
        var deleted = $"<w:tbl><w:tr><w:trPr><w:del w:id=\"1\"/></w:trPr><w:tc>{Item("SECRET", "1")}</w:tc></w:tr></w:tbl>";

        ContentOf(heading + Item("a", "1"), numbering).Should().Be("# Head\n\n2. a");
        ContentOf(table + Item("a", "1"), numbering).Should().Be("| cell |\n| --- |\n\n2. a");
        ContentOf(deleted + Item("a", "1"), numbering).Should().Be("1. a");
    }

    // A nested item stands under the text of the item above it, which a long number moves to the right.
    [Test]
    public void AnItemUnderALongNumber_IsIndentedToItsText()
    {
        var numbering = Definition("0", Level(0, "<w:start w:val=\"999999998\"/><w:numFmt w:val=\"decimal\"/>") + Level(1, Decimal) + Level(2, Decimal)) + Instance("1", "0");

        ContentOf(Item("a", "1") + Item("x", "1", 1) + Item("deep", "1", 2) + Item("b", "1"), numbering)
            .Should().Be($"999999998. a\n{new string(' ', 11)}1. x\n{new string(' ', 14)}1. deep\n999999999. b");
    }

    [Test]
    public void ANumberTooLongForMarkdown_IsNotWritten()
    {
        var numbering = Definition("0", Level(0, "<w:start w:val=\"999999999\"/><w:numFmt w:val=\"decimal\"/>")) + Instance("1", "0");

        ContentOf(Item("a", "1") + Item("b", "1") + Item("c", "1"), numbering).Should().Be("999999999. a\n1) b\n1) c");
    }

    [TestCase("1000000000")]
    [TestCase("2147483647")]
    [TestCase("2147483648")]
    [TestCase("99999999999999999999999999999999999999")]
    [TestCase("-3")]
    [TestCase("+3")]
    [TestCase("3.5")]
    [TestCase("0x10")]
    [TestCase(" 7")]
    [TestCase("")]
    public void AStartValueThatIsNoListNumber_StillWritesListMarkers(string start)
    {
        var inDefinition = Definition("0", Level(0, $"<w:start w:val=\"{start}\"/><w:numFmt w:val=\"decimal\"/>")) + Instance("1", "0");
        var inOverride = Definition("0", Level(0, Decimal)) + Instance("1", "0", StartOverride(0, start));
        var body = Item("a", "1") + Item("b", "1") + Item("c", "1");

        LinesOf(body, inDefinition).Should().HaveCount(3).And.OnlyContain(x => IsItem(x));
        LinesOf(body, inOverride).Should().HaveCount(3).And.OnlyContain(x => IsItem(x));
    }

    [Test]
    public void ALevelWithoutAStart_StartsAtZero_AndOneTheDocumentDoesNotDefine_AtOne()
    {
        var numbering = Definition("0", Level(0, "<w:numFmt w:val=\"decimal\"/>")) + Instance("1", "0") + Instance("2", "gone");

        ContentOf(Item("a", "1") + Item("b", "1") + Item("x", "1", 1), numbering).Should().Be("0. a\n1. b\n    1. x");
        ContentOf(Item("a", "2") + Item("b", "2"), numbering).Should().Be("1. a\n2. b");
    }

    // As before the numbering was read: 1 for every item, which Markdown counts itself.
    [Test]
    public void AListOfAnInstanceTheDocumentDoesNotDefine_IsWrittenWithoutNumbers()
    {
        var numbering = Definition("0", Level(0, Decimal)) + Instance("1", "0");

        ContentOf(Item("a", "7") + Item("b", "7") + Item("c", "8"), numbering).Should().Be("1. a\n1. b\n1. c");
        ContentOf(Item("a", "1") + Item("b", "7") + Item("c", "1"), numbering).Should().Be("1. a\n1) b\n\n2. c");
        ContentOf(Item("a", "7") + Item("b", "7"), string.Empty).Should().Be("1. a\n1. b");
    }

    [TestCaseSource(nameof(MalformedNumbering))]
    public void MalformedNumbering_IsReadWithoutFailing_AndWritesOnlyListMarkers(string numbering)
    {
        var body = Item("a", "1") + Item("x", "1", 1) + Item("b", "1") + Item("c", "2") + Item("deep", "2", 8) + Item("d", "0") + Item("e", "99999999999999999999") + Item("f", "1", 4000000);

        var lines = LinesOf(body, numbering);

        lines.Should().HaveCount(8);
        lines.Where(x => x != "d").Should().HaveCount(7).And.OnlyContain(x => IsItem(x));
    }

    [Test]
    public void DefinitionsAndInstances_AreKeptUpToABound()
    {
        var last = $"{WordNumbering.MaxDefinitions + 1}";
        var instances = string.Concat(Enumerable.Range(1, WordNumbering.MaxDefinitions + 1).Select(x => Instance($"{x}", "0", StartOverride(0, "5"))));
        var definitions = string.Concat(Enumerable.Range(1, WordNumbering.MaxDefinitions + 1).Select(x => Definition($"{x}", Level(0, "<w:start w:val=\"5\"/><w:numFmt w:val=\"decimal\"/>"))));

        ContentOf(Item("a", $"{WordNumbering.MaxDefinitions}") + WordFile.P("Between") + Item("b", last), Definition("0", Level(0, Decimal)) + instances)
            .Should().Be("5. a\n\nBetween\n\n1. b");
        ContentOf(Item("a", "1") + WordFile.P("Between") + Item("b", "2"), definitions + Instance("1", $"{WordNumbering.MaxDefinitions}") + Instance("2", last))
            .Should().Be("5. a\n\nBetween\n\n1. b");
    }

    // Every paragraph a list of its own that starts again: the work stays one step for a paragraph.
    [Test]
    public void ManyRestartingLists_AreReadInTime()
    {
        const int count = 5000;
        var numbering = Definition("0", string.Concat(Enumerable.Range(0, 9).Select(x => Level(x, Decimal))))
            + string.Concat(Enumerable.Range(1, count).Select(x => Instance($"{x}", "0", StartOverride(0, "999999999"))));
        var body = string.Concat(Enumerable.Range(1, count).Select(x => Item("a", $"{x}", x % 9)));
        var started = Stopwatch.GetTimestamp();

        var lines = LinesOf(body, numbering, 1024 * 1024);

        Stopwatch.GetElapsedTime(started).Should().BeLessThan(TimeSpan.FromSeconds(20));
        lines.Should().HaveCount(count).And.OnlyContain(x => IsItem(x));
    }

    private static IEnumerable<TestCaseData> MalformedNumbering()
    {
        var level = Level(0, Decimal);
        yield return Case("nothing", string.Empty);
        yield return Case("an instance of itself", Instance("1", "1") + Instance("2", "2"));
        yield return Case("an instance without a definition's id", "<w:num w:numId=\"1\"/><w:num w:numId=\"2\"><w:abstractNumId/></w:num>");
        yield return Case("no ids", $"<w:abstractNum>{level}</w:abstractNum><w:num><w:abstractNumId w:val=\"0\"/><w:lvlOverride><w:startOverride/></w:lvlOverride></w:num>");
        yield return Case(
            "an id twice",
            Definition("0", level) + Definition("0", Level(0, "<w:start w:val=\"9\"/><w:numFmt w:val=\"bullet\"/>")) + Instance("1", "0") + Instance("1", "0", StartOverride(0, "9")) + Instance("2", "0"));
        yield return Case(
            "levels that are none",
            Definition("0", "<w:lvl><w:start w:val=\"4\"/></w:lvl><w:lvl w:ilvl=\"9\"><w:start w:val=\"4\"/></w:lvl><w:lvl w:ilvl=\"-1\"><w:start w:val=\"4\"/></w:lvl><w:lvl w:ilvl=\"99999999999\"><w:numFmt w:val=\"bullet\"/></w:lvl>")
                + Instance("1", "0")
                + Instance("2", "0"));
        yield return Case(
            "overrides of levels that are none",
            Definition("0", level)
                + Instance("1", "0", StartOverride(9, "4") + "<w:lvlOverride><w:startOverride w:val=\"4\"/><w:lvl w:ilvl=\"0\"><w:numFmt w:val=\"bullet\"/></w:lvl></w:lvlOverride><w:lvlOverride w:ilvl=\"x\"><w:lvl/></w:lvlOverride>")
                + Instance("2", "0"));
        yield return Case(
            "values that are none",
            Definition("0", Level(0, "<w:start/><w:numFmt/><w:lvlRestart/>") + Level(1, "<w:start w:val=\"x\"/><w:numFmt w:val=\"&lt;b&gt;\"/><w:lvlRestart w:val=\"99999999999\"/>") + Level(8, "<w:lvlRestart w:val=\"-1\"/>"))
                + Instance("1", "0")
                + Instance("2", "0"));
        yield return Case(
            "parts out of place",
            "<w:lvl w:ilvl=\"0\"><w:start w:val=\"4\"/></w:lvl><w:startOverride w:val=\"4\"/><w:lvlOverride w:ilvl=\"0\"><w:lvl w:ilvl=\"0\"/></w:lvlOverride><w:abstractNumId w:val=\"0\"/>"
                + Definition("0", "<w:abstractNumId w:val=\"0\"/>" + StartOverride(0, "4") + level)
                + $"<w:num w:numId=\"1\">{level}<w:abstractNumId w:val=\"0\"/></w:num>"
                + Instance("2", "0"));
        yield return Case("a definition in an instance", $"<w:num w:numId=\"1\"><w:abstractNumId w:val=\"0\"/>{Definition("0", level)}{StartOverride(0, "4")}</w:num>" + Instance("2", "0"));
        yield return Case(
            "elements of another kind",
            "<x:abstractNum xmlns:x=\"urn:other\" x:abstractNumId=\"0\"><x:lvl x:ilvl=\"0\"><x:start x:val=\"4\"/></x:lvl></x:abstractNum>" + Instance("1", "0") + Instance("2", "0"));

        static TestCaseData Case(string name, string numbering) => new TestCaseData(numbering).SetArgDisplayNames(name);
    }

    private static string Definition(string id, string levels) => $"<w:abstractNum w:abstractNumId=\"{id}\">{levels}</w:abstractNum>";

    private static string Level(int level, string content) => $"<w:lvl w:ilvl=\"{level}\">{content}</w:lvl>";

    private static string Instance(string id, string definition, string overrides = "") => $"<w:num w:numId=\"{id}\"><w:abstractNumId w:val=\"{definition}\"/>{overrides}</w:num>";

    private static string StartOverride(int level, string start) => $"<w:lvlOverride w:ilvl=\"{level}\"><w:startOverride w:val=\"{start}\"/></w:lvlOverride>";

    private static string NumPr(string instance, int level) => $"<w:numPr><w:ilvl w:val=\"{level}\"/><w:numId w:val=\"{instance}\"/></w:numPr>";

    private static string Item(string text, string instance, int level = 0) => WordFile.P(text, NumPr(instance, level));

    private static string ContentOf(string body, string numbering, int maxText = 64 * 1024)
        => UploadedDocumentExtractor.Extract("a.docx", WordFile.Of(body, numbering: numbering), maxText, CancellationToken.None).Content;

    private static string[] LinesOf(string body, string numbering, int maxText = 64 * 1024)
    {
        return ContentOf(body, numbering, maxText)
            .Split('\n')
            .Where(x => x.Length > 0)
            .ToArray();
    }

    // What Markdown takes for a list item: a bullet, or at most nine digits and their closing character.
    private static bool IsItem(string line) => Regex.IsMatch(line, @"^ *(-|[0-9]{1,9}[.)]) \S", RegexOptions.None, TimeSpan.FromSeconds(1));
}
