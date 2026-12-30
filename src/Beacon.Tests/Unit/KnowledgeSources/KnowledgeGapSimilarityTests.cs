using Beacon.Core.KnowledgeSources.Suggestions;
using FluentAssertions;
using NUnit.Framework;

namespace Beacon.Tests.Unit.KnowledgeSources;

/// <summary>
/// Which reported questions count as the same gap. The comparison is of words, not of meaning: the last cases pin what it
/// does not see.
/// </summary>
[TestFixture]
public class KnowledgeGapSimilarityTests
{
    [TestCase("How do I export an invoice?", "how can we export invoices")]
    [TestCase("Export an invoice", "INVOICE: export!")]
    [TestCase("Što je kašnjenje plaćanja?", "sto je kasnjenje placanja")]
    [TestCase("What’s the refund limit?", "what's the refund limit")]
    [TestCase("What is form 12 for?", "form 12?")]
    [TestCase("What is it?", "what is it")]
    [TestCase("为什么？", "为什么")]
    [TestCase("???", "???")]
    public void TheSameQuestionInOtherWords_IsOneGap(string first, string second)
    {
        KnowledgeGapSimilarity.MostSimilar(second, [(1, first)]).Should().Be(1);
        KnowledgeGapSimilarity.MostSimilar(first, [(1, second)]).Should().Be(1);
    }

    [TestCase("How do I export an invoice?", "How do I delete an invoice?")]
    [TestCase("What is form 12 for?", "What is form 13 for?")]
    [TestCase("How do I reset my password?", "How do I change the billing address?")]
    [TestCase("???", "!!!")]
    [TestCase("How do I cancel an order?", "Stopping a purchase")]
    public void AnotherQuestion_IsAnotherGap(string first, string second)
    {
        KnowledgeGapSimilarity.MostSimilar(second, [(1, first)]).Should().BeNull();
    }

    [Test]
    public void TheMostSimilarWins_AndTheOldestOfEquals()
    {
        KnowledgeGapSimilarity.MostSimilar(
                "export paid invoice archive",
                [(3, "export paid invoice"), (9, "archive export paid invoices"), (5, "export paid invoice archive")])
            .Should().Be(5);
        KnowledgeGapSimilarity.MostSimilar("export", []).Should().BeNull();
    }
}
