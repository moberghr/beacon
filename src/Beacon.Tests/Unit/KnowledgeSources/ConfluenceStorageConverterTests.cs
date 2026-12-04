using System.Text;
using Beacon.Core.KnowledgeSources;
using FluentAssertions;
using NUnit.Framework;

namespace Beacon.Tests.Unit.KnowledgeSources;

/// <summary>
/// Confluence storage format to Markdown: each construct a page commonly carries, macros reduced to their body (never
/// their parameters), mentions and attachments dropped, HTML entities decoded without a DTD, and malformed, hostile,
/// oversized or deeply nested markup falling back to stripped text without throwing.
/// </summary>
[TestFixture]
public class ConfluenceStorageConverterTests
{
    [TestCase(null)]
    [TestCase("")]
    [TestCase("   \n ")]
    public void NoBody_IsEmpty(string? storage)
    {
        ConfluenceStorageConverter.Convert(storage).Should().Be(new ConfluenceMarkdown(string.Empty, false));
    }

    [Test]
    public void HeadingsAndParagraphs_BecomeMarkdownBlocks()
    {
        var markdown = Convert("<h1>Orders</h1><p>The   orders\n table.</p><h3>Columns</h3><p>Second paragraph.</p><hr/>");

        markdown.Should().Be("# Orders\n\nThe orders table.\n\n### Columns\n\nSecond paragraph.\n\n---");
    }

    [Test]
    public void Emphasis_InlineCode_AndLineBreaks_StayInline()
    {
        var markdown = Convert("<p>Some <strong>bold</strong>, <em>italic</em>, <s>gone</s> and <code>dotnet test</code>.<br/>Next line</p>");

        markdown.Should().Be("Some **bold**, *italic*, ~~gone~~ and `dotnet test`.\nNext line");
    }

    [Test]
    public void InlineCodeHoldingABacktick_UsesALongerDelimiter()
    {
        Convert("<p><code>a`b</code></p>").Should().Be("``a`b``");
    }

    [Test]
    public void Links_KeepTheirTarget_OnlyForWebAndMailAddresses()
    {
        var markdown = Convert(
            "<p>See <a href=\"https://example.test/docs?a=1\">the [docs]</a>, <a href=\"mailto:team@example.test\">mail</a>"
            + " and <a href=\"javascript:alert(1)\">this</a> or <a href=\"/relative\">that</a>.</p>");

        markdown.Should().Be(
            "See [the \\[docs\\]](https://example.test/docs?a=1), [mail](mailto:team@example.test) and this or that.");
    }

    [Test]
    public void ConfluencePageLinks_KeepTheirText()
    {
        var markdown = Convert(
            "<p>Read <ac:link><ri:page ri:content-title=\"Runbook\" /></ac:link> and "
            + "<ac:link><ri:page ri:content-title=\"Deploys\" /><ac:plain-text-link-body><![CDATA[the deploy guide]]></ac:plain-text-link-body></ac:link>"
            + " and <ac:link><ri:url ri:value=\"https://status.example.test\" /><ac:link-body>status <em>page</em></ac:link-body></ac:link>.</p>");

        markdown.Should().Be("Read Runbook and the deploy guide and [status *page*](https://status.example.test/).");
    }

    [Test]
    public void Lists_AreNestedAndNumbered()
    {
        var markdown = Convert(
            "<ul><li>One</li><li>Two<ul><li>Two a</li><li>Two b</li></ul></li></ul>"
            + "<ol start=\"3\"><li>Third</li><li><p>Fourth</p><ol><li>Inner</li></ol></li></ol>");

        markdown.Should().Be("- One\n- Two\n  - Two a\n  - Two b\n\n3. Third\n4. Fourth\n   1. Inner");
    }

    [Test]
    public void TaskLists_BecomeCheckboxes()
    {
        var markdown = Convert(
            "<ac:task-list>"
            + "<ac:task><ac:task-id>1</ac:task-id><ac:task-status>complete</ac:task-status><ac:task-body>Ship</ac:task-body></ac:task>"
            + "<ac:task><ac:task-id>2</ac:task-id><ac:task-status>incomplete</ac:task-status><ac:task-body>Announce</ac:task-body></ac:task>"
            + "</ac:task-list>");

        markdown.Should().Be("- [x] Ship\n- [ ] Announce");
    }

    [Test]
    public void Tables_TakeTheirFirstRowAsTheHeader()
    {
        var markdown = Convert(
            "<table><colgroup><col/><col/></colgroup><tbody>"
            + "<tr><th><p>Name</p></th><th><p>Owner</p></th></tr>"
            + "<tr><td><p>Orders</p></td><td><p>Sales | Ops</p></td></tr>"
            + "<tr><td>Refunds</td></tr>"
            + "</tbody></table>");

        markdown.Should().Be("| Name | Owner |\n| --- | --- |\n| Orders | Sales \\| Ops |\n| Refunds | |");
    }

    [Test]
    public void CodeMacros_BecomeFencedBlocks_WithTheirLanguage()
    {
        var markdown = Convert(
            "<ac:structured-macro ac:name=\"code\" ac:schema-version=\"1\">"
            + "<ac:parameter ac:name=\"language\">SQL</ac:parameter><ac:parameter ac:name=\"title\">Query</ac:parameter>"
            + "<ac:plain-text-body><![CDATA[SELECT id\n  FROM orders\n WHERE total > 10 && x < 3;]]></ac:plain-text-body>"
            + "</ac:structured-macro>");

        markdown.Should().Be("```sql\nSELECT id\n  FROM orders\n WHERE total > 10 && x < 3;\n```");
    }

    [Test]
    public void ACodeBodyHoldingAFence_GetsALongerFence_AndAnUnsafeLanguageIsDropped()
    {
        var markdown = Convert(
            "<ac:structured-macro ac:name=\"code\"><ac:parameter ac:name=\"language\">bad lang!</ac:parameter>"
            + "<ac:plain-text-body><![CDATA[```\ninner\n```]]></ac:plain-text-body></ac:structured-macro>");

        markdown.Should().Be("````\n```\ninner\n```\n````");
    }

    [Test]
    public void Preformatted_KeepsItsLines()
    {
        Convert("<pre>a\n  b</pre>").Should().Be("```\na\n  b\n```");
    }

    [TestCase("info", "Info")]
    [TestCase("note", "Note")]
    [TestCase("warning", "Warning")]
    [TestCase("tip", "Tip")]
    public void Panels_BecomeLabelledQuotes(string macro, string label)
    {
        var markdown = Convert(
            $"<ac:structured-macro ac:name=\"{macro}\"><ac:rich-text-body><p>Do not drop prod.</p><p>Ever.</p></ac:rich-text-body></ac:structured-macro>");

        markdown.Should().Be($"> **{label}**\n>\n> Do not drop prod.\n>\n> Ever.");
    }

    [Test]
    public void APanelTitle_JoinsItsLabel()
    {
        var markdown = Convert(
            "<ac:structured-macro ac:name=\"warning\"><ac:parameter ac:name=\"title\">Careful</ac:parameter>"
            + "<ac:rich-text-body><p>Read first.</p></ac:rich-text-body></ac:structured-macro>");

        markdown.Should().Be("> **Warning: Careful**\n>\n> Read first.");
    }

    [Test]
    public void AnUnknownMacro_KeepsItsBody_NeverItsParameters()
    {
        var markdown = Convert(
            "<p>Before</p><ac:structured-macro ac:name=\"expand\"><ac:parameter ac:name=\"title\">PARAM-SECRET</ac:parameter>"
            + "<ac:rich-text-body><p>Hidden text</p></ac:rich-text-body></ac:structured-macro>"
            + "<ac:structured-macro ac:name=\"jira\"><ac:parameter ac:name=\"key\">OPS-1</ac:parameter></ac:structured-macro>");

        markdown.Should().Be("Before\n\nHidden text");
    }

    [Test]
    public void AStatusMacro_KeepsItsTitle()
    {
        var markdown = Convert(
            "<p>State: <ac:structured-macro ac:name=\"status\"><ac:parameter ac:name=\"colour\">Green</ac:parameter>"
            + "<ac:parameter ac:name=\"title\">DONE</ac:parameter></ac:structured-macro>.</p>");

        markdown.Should().Be("State: [DONE].");
    }

    [Test]
    public void Mentions_Attachments_AndEmoticons_AreDropped_AndImagesKeepTheirAltText()
    {
        var markdown = Convert(
            "<p>Ask <ac:link><ri:user ri:account-id=\"5b10ac8d82e05b22cc7d4ef5\" /></ac:link> today <ac:emoticon ac:name=\"smile\" /></p>"
            + "<p><ac:image ac:alt=\"Architecture diagram\"><ri:attachment ri:filename=\"arch.png\" /></ac:image></p>"
            + "<p><ac:image><ri:attachment ri:filename=\"secret-name.png\" /></ac:image><img src=\"x.png\" alt=\"Flow\"/></p>");

        markdown.Should().Be("Ask today\n\nArchitecture diagram\n\nFlow");
    }

    [Test]
    public void ABlockQuote_IsQuoted()
    {
        Convert("<blockquote><p>Quoted</p><p>Twice</p></blockquote>").Should().Be("> Quoted\n>\n> Twice");
    }

    [Test]
    public void HtmlEntities_AreDecoded_WithoutADtd()
    {
        var result = ConfluenceStorageConverter.Convert("<p>A&nbsp;B &mdash; C &amp; D &lt;tag&gt; &copy; &hellip; &#169; &#x1F600; &bogus; 5 & 6</p>");

        result.IsPlainTextFallback.Should().BeFalse();
        result.Text.Should().Be("A B — C & D <tag> © … © \U0001F600 &bogus; 5 & 6");
    }

    [Test]
    public void InvalidCharacterReferences_AndControlCharacters_DoNotBreakTheParse()
    {
        var result = ConfluenceStorageConverter.Convert("<p>a&#1;b\u0001c&#xD800;d</p>");

        result.IsPlainTextFallback.Should().BeFalse();
        result.Text.Should().Be("a�bc�d");
    }

    [TestCase("<p>Unclosed <strong>bold</p><p>after</p>", "Unclosed bold\n\nafter")]
    [TestCase("<p>One</p></root><p>Two</p>", "One\n\nTwo")]
    [TestCase("<p a=1>Bare attribute</p>", "Bare attribute")]
    public void MalformedMarkup_FallsBackToItsText(string storage, string expected)
    {
        var result = ConfluenceStorageConverter.Convert(storage);

        result.IsPlainTextFallback.Should().BeTrue();
        result.Text.Should().Be(expected);
    }

    [Test]
    public void AnEntityExpansionAttempt_IsNeverExpanded()
    {
        const string storage =
            "<!DOCTYPE lolz [<!ENTITY lol \"lol\"><!ENTITY lol2 \"&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;\">"
            + "<!ENTITY lol3 \"&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;\">]><p>&lol3;</p>";

        var result = ConfluenceStorageConverter.Convert(storage);

        result.Text.Should().NotContain("lollol").And.NotContain("ENTITY");
        result.Text.Length.Should().BeLessThan(storage.Length);
    }

    [Test]
    public void AnExternalEntity_IsNeverResolved()
    {
        var file = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"xxe-{Guid.NewGuid():N}.txt");
        File.WriteAllText(file, "XXE-FILE-CONTENT");
        try
        {
            var storage = $"<!DOCTYPE p [<!ENTITY xxe SYSTEM \"{new Uri(file).AbsoluteUri}\">]><p>&xxe;</p>";

            var result = ConfluenceStorageConverter.Convert(storage);

            result.Text.Should().NotContain("XXE-FILE-CONTENT").And.Be("&xxe;");
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Test]
    public void DeepNesting_IsKeptAsText_WithoutThrowing()
    {
        const int levels = 5_000;
        var storage = new StringBuilder();
        storage.Insert(0, "<div><span>", levels).Append("deep text").Insert(storage.Length, "</span></div>", levels);

        var result = ConfluenceStorageConverter.Convert(storage.ToString());

        result.Text.Should().Be("deep text");
        result.IsPlainTextFallback.Should().BeTrue("content below the depth limit was kept as plain text");
    }

    [Test]
    public void NestingWithinTheLimit_IsNoFallback_AfterADeepPage()
    {
        var deep = new StringBuilder();
        deep.Insert(0, "<div>", ConfluenceStorageConverter.MaxDepth + 5).Append("deep").Insert(deep.Length, "</div>", ConfluenceStorageConverter.MaxDepth + 5);
        ConfluenceStorageConverter.Convert(deep.ToString()).IsPlainTextFallback.Should().BeTrue();

        var shallow = new StringBuilder();
        shallow.Insert(0, "<div>", ConfluenceStorageConverter.MaxDepth - 2).Append("<p>shallow</p>").Insert(shallow.Length, "</div>", ConfluenceStorageConverter.MaxDepth - 2);
        var result = ConfluenceStorageConverter.Convert(shallow.ToString());

        result.Text.Should().Be("shallow");
        result.IsPlainTextFallback.Should().BeFalse();
    }

    [Test]
    public void ABodyOverTheLimit_KeepsTheStrippedTextOfItsStart()
    {
        var storage = $"<p>{new string('a', ConfluenceStorageConverter.MaxInputLength)}</p><p>TAIL</p>";

        var result = ConfluenceStorageConverter.Convert(storage);

        result.IsPlainTextFallback.Should().BeTrue();
        result.Text.Should().NotContain("TAIL").And.StartWith("aaa");
        result.Text.Length.Should().BeLessThanOrEqualTo(ConfluenceStorageConverter.MaxInputLength);
    }

    [Test]
    public void ToMarkdown_IsTheConvertedText()
    {
        ConfluenceStorageConverter.ToMarkdown("<h2>Title</h2><p>Body</p>").Should().Be("## Title\n\nBody");
    }

    [Test]
    public void StrippedText_DropsTagsCommentsAndDeclarations_KeepingCdataAndLineBreaks()
    {
        var text = ConfluenceStorageConverter.StrippedText(
            "<?xml version=\"1.0\"?><!-- hidden --><!DOCTYPE x [<!ENTITY y \"z\">]><h1>Title</h1><p>a &amp; b<br/>c</p><![CDATA[<raw>]]> 1 < 2");

        text.Should().Be("Title\n\na & b\nc\n<raw> 1 < 2");
    }

    private static string Convert(string storage)
    {
        var result = ConfluenceStorageConverter.Convert(storage);
        result.IsPlainTextFallback.Should().BeFalse("the markup is well-formed storage format");

        return result.Text;
    }
}
