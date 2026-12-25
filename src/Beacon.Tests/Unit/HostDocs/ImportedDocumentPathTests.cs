using Beacon.Core.HostDocs;
using FluentAssertions;
using NUnit.Framework;

namespace Beacon.Tests.Unit.HostDocs;

[TestFixture]
public class ImportedDocumentPathTests
{
    // The lookup relies on it: a path the writer takes for a stored one must have the stored one's canonical path.
    [Test]
    public void EveryLetterTheWriterTakesForTheSame_HasTheSameCanonicalForm_OfTheSameLength()
    {
        var canonicalOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var wrong = new List<string>();
        for (var codePoint = 0; codePoint <= 0x10FFFF; codePoint++)
        {
            if (codePoint is >= 0xD800 and <= 0xDFFF)
            {
                continue;
            }

            var letter = char.ConvertFromUtf32(codePoint);
            var canonical = ImportedDocumentPath.Canonical(letter);
            canonicalOf.TryAdd(letter, canonical);
            if (canonicalOf[letter] != canonical || canonical.Length != letter.Length)
            {
                wrong.Add($"U+{codePoint:X}");
            }
        }

        wrong.Should().BeEmpty();
        canonicalOf.Count.Should().BeLessThan(0x10FFFF - 0x7FF, "some letters differ in case only");
    }

    [TestCase("docs/Guide.md", "DOCS/GUIDE.MD")]
    [TestCase("\u00E4rger.md", "\u00C4RGER.MD")]
    [TestCase("stra\u00DFe.md", "STRA\u00DFE.MD")]
    [TestCase("\u0131.md", "\u0131.MD")]
    public void Canonical_FoldsLetterByLetter_WhateverTheCulture(string path, string canonical)
    {
        ImportedDocumentPath.Canonical(path).Should().Be(canonical);
    }
}
