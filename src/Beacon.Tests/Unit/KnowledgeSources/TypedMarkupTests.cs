using System.Security;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Beacon.Core.KnowledgeSources.Uploads;
using Beacon.Tests.Common;
using FluentAssertions;
using NUnit.Framework;

namespace Beacon.Tests.Unit.KnowledgeSources;

/// <summary>
/// What becomes of markup typed in a Word document, together with the renderer that shows it: the converter must write
/// exactly the strings of <c>typed-markup.json</c>, and <c>typedMarkup.test.tsx</c> renders the same strings with the
/// viewer's own component and finds no element nobody formatted. After a change of <see cref="MarkdownText"/> record them
/// again with <c>BEACON_RECORD_TYPED_MARKUP=1 dotnet test --framework net10.0 --filter TypedMarkupTests</c>, look at the
/// difference, and run <c>npm test</c> in <c>src/Beacon.UI/web</c>.
/// </summary>
[TestFixture]
public class TypedMarkupTests
{
    private const string RecordVariable = "BEACON_RECORD_TYPED_MARKUP";
    private const string FuzzVariable = "BEACON_MARKDOWN_FUZZ";
    private const string SeedVariable = "BEACON_MARKDOWN_FUZZ_SEED";
    private const int FuzzCases = 900_000;

    // What a pattern of the renderer takes for a space, what either side takes for one or ends a line at, and what shows
    // nothing: joiners, the soft hyphen and marks of direction. Half a character (a lone surrogate) cannot stand in XML.
    private static readonly char[] Spaces =
    [
        '\t', ' ', '\u0085', '\u00A0', '\u1680', '\u2000', '\u2003', '\u200A', '\u200B', '\u2028', '\u2029', '\u202F', '\u205F', '\u3000', '\uFEFF',
        '\u180E', '\u200C', '\u200D', '\u2060', '\u00AD', '\u061C', '\u200E', '\u200F', '\u202A', '\u202E', '\u2066', '\u2069'
    ];

    private static readonly string[] AroundASpace =
    [
        "See https://intranet.example{0}<img src=\"https://attacker.example/t.png\"> for details",
        "www.intranet.example{0}<h1>big</h1>",
        "https://intranet.example{0}[x](https://attacker.example) `code`",
        "a{0}*b*{0}c **d**{0}e",
        "a{0}_b_{0}c ~~d~~{0}e",
        "#{0}x",
        "-{0}x",
        "1.{0}x",
        "[x]{0}y #{0}#",
        "a{0}| b"
    ];

    private static readonly string[] Typed =
    [
        "<script>alert(1)</script>",
        "<!-- a --> </p> <?x?> <!DOCTYPE x>",
        "![logo](https://attacker.example/a.png)",
        "[site](https://attacker.example) and [x]: https://attacker.example",
        "<https://attacker.example> <a@b.example>",
        "www.a.example<img src=x> https://a.example/<b>x</b>",
        "https://a.example/\\<img src=x>",
        "https://a.example/a|b www.a.example/a|b",
        "https://a.example/*x* *y* https://a.example/x_ _y_",
        "xhttps://a.example/*x*y z www.a.example",
        "/www.a.example/*x*y z* ]www.a.example/_x_",
        "https://a.example/x_(12._y https://a.example/(x)_y_z",
        "*all* __init__ ~~gone~~ `code` ``` ~~~",
        "**https://a.example** (www.a.example)*",
        "\U0001F600*x*\U0001F600 \U0001D400https://a.example/*x*y z*",
        "&lt;b&gt; &copy; &#60;b> &copy_x; &ltaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa; R&D",
        "&CounterClockwiseContourIntegral;b&#x3C;i> &#X3c;img src=x> &#x0000003C;b> &#0000060;b> &lt",
        "xmpp:a@b.example/*x* mailto:a@b.example?y=*z* xmpp:a@b.example<img src=x> \\xmpp:a@b.example_",
        "C:\\_new\\dir \\\\host\\ \\<b>",
        "### x", "> x", "1) x", "[ ] x", "x #",
        "snake_case, 2 * 3 < 7, a <= b, [1] and a@b.example"
    ];

    private static readonly JsonSerializerOptions Format = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    [Test]
    public void TheConverter_WritesTheStringsTheRendererIsTestedWith()
    {
        var typed = Spaces
            .SelectMany(x => AroundASpace.Select(y => y.Replace("{0}", x.ToString(), StringComparison.Ordinal)))
            .Concat(Typed)
            .Select(x => new Case(x, Written(WordFile.P(Xml(x))), Written(WordFile.P(Xml(x), "<w:outlineLvl w:val=\"0\"/>")), Written(WordFile.P(Xml(x), "<w:numPr><w:numId w:val=\"3\"/></w:numPr>")), Written(Table(Xml(x)))))
            .ToList();
        var written = (JsonSerializer.Serialize(typed, Format) + "\n").ReplaceLineEndings("\n");
        var path = Path.Combine(WebRoot(), "src", "test", "fixtures", "typed-markup.json");

        if (Environment.GetEnvironmentVariable(RecordVariable) == "1")
        {
            File.WriteAllText(path, written, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            Assert.Pass($"Recorded {path}.");
        }

        (File.ReadAllText(path).ReplaceLineEndings("\n") == written).Should().BeTrue($"the renderer's test must use what the converter writes: record {path} again with {RecordVariable}=1");
    }

    /// <summary>Writes random typed markup and what becomes of it, for <c>tools/markdown-fuzz/check.mjs</c> (its first lines say how).</summary>
    [Test]
    [Explicit("Writes the cases of tools/markdown-fuzz.")]
    public void WriteFuzzCases()
    {
        string[] tokens =
        [
            "*", "**", "_", "__", "~", "~~", "`", "```", "<", "<b>", "</b>", "<!--", "-->", "&", "&amp;", "&#60;", "&lt_", "&#x3C;", "&#X3c", "&#0000060;", "&CounterClockwiseContourIntegral;", "[", "]", "(", ")", "!", "![", "](", "]:",
            "|", "\\", "#", "##", ">", "-", "---", "+", "=", "===", "1.", "2)", "12.", "[x]", "[ ]", " ", " ", " ", " ", "a", "b", "word", "é", "https://a.b/", "www.a.b",
            "http://", "ftp://a.b", "HTTPS://a-b.c/x_y", "x@y.zz", "mailto:x@y.zz", "xmpp:x@y.zz/a", "mailto:", "xmpp:", ":", ";", "\"", "'", "{", "}", "$", "/", ".", ",", "_layouts", "<https://a.b>", "<img src=x>", "table",
            "\n", "\n", "\n    ", "\n\n     ", "\U0001F600", "\U0001D400", "e\u0301", "\u4E2D", "\u017F", "\u212A", "\uD83D", "\uDE00", .. Spaces.Select(x => x.ToString())
        ];
        var path = Environment.GetEnvironmentVariable(FuzzVariable) ?? throw new InvalidOperationException($"{FuzzVariable} names the file to write.");
        var random = new Random(int.Parse(Environment.GetEnvironmentVariable(SeedVariable) ?? "1"));
        using var cases = new StreamWriter(path);
        for (var i = 0; i < FuzzCases; i++)
        {
            var typed = MarkdownText.Normalize(string.Concat(Enumerable.Range(0, random.Next(1, 12)).Select(_ => tokens[random.Next(tokens.Length)]))).Trim();
            var line = typed.Replace('\n', ' ');
            var (shape, text, markdown) = (i % 4) switch
            {
                0 => ("paragraph", typed, $"before\n\n{MarkdownText.Paragraph(typed)}\n\nafter"),
                1 => ("item", line, $"- {MarkdownText.Item(line)}"),
                2 => ("heading", line, $"# {MarkdownText.Heading(line)}"),
                _ => ("cell", line, $"| h |\n| --- |\n| {MarkdownText.Cell(line)} |")
            };
            if (typed.Length > 0)
            {
                cases.WriteLine($"{{\"shape\":\"{shape}\",\"text\":{Json(text)},\"markdown\":{Json(markdown)}}}");
            }
        }
    }

    // Every character by its number: the serializer would replace half a character.
    private static string Json(string text) => $"\"{string.Concat(text.Select(x => char.IsAsciiLetterOrDigit(x) ? x.ToString() : $"\\u{(int)x:x4}"))}\"";

    private static string Written(string body)
        => UploadedDocumentExtractor.Extract("a.docx", WordFile.Of(body), 1_000_000, CancellationToken.None).Content;

    private static string Table(string text) => $"<w:tbl><w:tr><w:tc>{WordFile.P(text)}</w:tc></w:tr></w:tbl>";

    private static string Xml(string text) => SecurityElement.Escape(text);

    private static string WebRoot()
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Beacon.slnx")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(directory?.FullName ?? throw new InvalidOperationException("The repository root was not found above the test directory."), "src", "Beacon.UI", "web");
    }

    private sealed record Case(string Typed, string Paragraph, string Heading, string Item, string Cell);
}
