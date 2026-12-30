using Beacon.Core.Data.Enums;
using FluentAssertions;
using NUnit.Framework;

namespace Beacon.Tests.Unit.RowData;

/// <summary>
/// The one rule that tells which documentation sections can list values discovered in the data: every type but those
/// declared safe, so a type added later or stored by a newer version counts as listing values until it is declared.
/// </summary>
[TestFixture]
public class ProjectDocSectionTypesTests
{
    [Test]
    public void ListingValues_AreTheTypesNotDeclaredSafe()
    {
        ProjectDocSectionTypes.ListingValues.Should().BeEquivalentTo(
        [
            ProjectDocSectionType.BusinessDomains,
            ProjectDocSectionType.DataModel,
            ProjectDocSectionType.Glossary
        ]);
        ProjectDocSectionTypes.ListingValues.Concat(ProjectDocSectionTypes.NotListingValues).Should().BeEquivalentTo(Enum.GetValues<ProjectDocSectionType>());
    }

    [TestCase(-1)]
    [TestCase(8)]
    [TestCase(99)]
    public void ATypeTheCodeDoesNotKnow_ListsValues(int stored)
    {
        ((ProjectDocSectionType)stored).ListsValues().Should().BeTrue();
    }
}
