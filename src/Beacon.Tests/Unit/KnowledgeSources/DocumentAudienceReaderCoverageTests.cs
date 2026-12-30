using System.Text.RegularExpressions;
using FluentAssertions;
using NUnit.Framework;

namespace Beacon.Tests.Unit.KnowledgeSources;

/// <summary>
/// A source scan of every production file that names <c>IDocumentAudienceResolver</c> (§1.18). A host may supply its own
/// resolver, so what it answers never widens the credential: each file caps it by the request's principal, or runs only
/// behind one that does. The list is exact: a new reader fails until it is reviewed and the list says what caps it.
/// </summary>
[TestFixture]
public class DocumentAudienceReaderCoverageTests
{
    private static readonly Dictionary<string, string> Readers = new(StringComparer.Ordinal)
    {
        ["src/Beacon.Core/HostDocs/IDocumentAudienceResolver.cs"] = "the contract, Beacon's own resolver and the caps",
        ["src/Beacon.Core/HostDocs/DocumentAudienceRefusals.cs"] = "records the narrower of the two, decides nothing",
        ["src/Beacon.Core/ServiceConfiguration.cs"] = "registers the resolver",
        ["src/Beacon.MCP/ServiceConfiguration.cs"] = "registers the resolver",
        ["src/Beacon.Core/Authorization/ProjectAccess/ProjectAuthorizationBehavior.cs"] = "caps every mediator request, the document reads included",
        ["src/Beacon.Core/Handlers/Projects/GetImportedDocumentHandler.cs"] = "behind ProjectAuthorizationBehavior",
        ["src/Beacon.Core/Handlers/Projects/GetImportedDocumentsHandler.cs"] = "behind ProjectAuthorizationBehavior",
        ["src/Beacon.Core/Handlers/KnowledgeSources/GetQuestionAnswersHandler.cs"] = "behind ProjectAuthorizationBehavior",
        ["src/Beacon.Core/Handlers/KnowledgeSources/GetUploadedDocumentsHandler.cs"] = "behind ProjectAuthorizationBehavior",
        ["src/Beacon.Api/Authentication/DocumentAudienceEndpointFilter.cs"] = "caps every REST route, and the hub through it",
        ["src/Beacon.MCP/Services/McpDocumentAudienceFilter.cs"] = "caps every tool call and list",
        ["src/Beacon.MCP/Tools/ToolHelper.cs"] = "behind McpDocumentAudienceFilter; refuses an answer wider than the resolver's highest or than the requested audience",
        ["src/Beacon.MCP/Tools/GetContextTool.cs"] = "through ToolHelper",
        ["src/Beacon.MCP/Tools/ProjectGetDocumentationTool.cs"] = "through ToolHelper",
        ["src/Beacon.MCP/Tools/ProjectSearchTool.cs"] = "through ToolHelper"
    };

    [Test]
    public void EveryReaderOfTheAudienceResolver_IsListed_WithWhatCapsIt()
    {
        ProductionFilesMatching(@"\bIDocumentAudienceResolver\b").Should().BeEquivalentTo(Readers.Keys);
    }

    // The tools have the resolver only to hand it to ToolHelper, which refuses what is wider.
    [Test]
    public void OnlyTheToolHelper_ResolvesARequestedAudience()
    {
        ProductionFilesMatching(@"\baudiences?\.Resolve\(").Should().Equal("src/Beacon.MCP/Tools/ToolHelper.cs");
    }

    // Whoever reads the highest audience itself, not through the caps: the handlers run behind the pipeline's cap, and no
    // route or request of theirs names an audience a resolver could widen.
    [Test]
    public void OnlyTheListedFiles_ReadTheHighestAudience()
    {
        ProductionFilesMatching(@"\baudiences?\??\.Highest\b").Should().Equal(
            "src/Beacon.Core/Handlers/KnowledgeSources/GetQuestionAnswersHandler.cs",
            "src/Beacon.Core/Handlers/KnowledgeSources/GetUploadedDocumentsHandler.cs",
            "src/Beacon.Core/Handlers/Projects/GetImportedDocumentHandler.cs",
            "src/Beacon.Core/Handlers/Projects/GetImportedDocumentsHandler.cs",
            "src/Beacon.Core/HostDocs/IDocumentAudienceResolver.cs",
            "src/Beacon.MCP/Tools/ToolHelper.cs");
    }

    private static List<string> ProductionFilesMatching(string pattern)
    {
        var root = RepositoryRoot();

        return Directory
            .EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Select(x => (Full: x, Relative: Path.GetRelativePath(root, x).Replace('\\', '/')))
            .Where(x => !x.Relative.StartsWith("src/Beacon.Tests/", StringComparison.Ordinal))
            .Where(x => !x.Relative.Contains("/obj/", StringComparison.Ordinal) && !x.Relative.Contains("/bin/", StringComparison.Ordinal))
            .Where(x => Regex.IsMatch(File.ReadAllText(x.Full), pattern, RegexOptions.None, TimeSpan.FromSeconds(1)))
            .Select(x => x.Relative)
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Beacon.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Beacon.slnx was not found above the test directory.");
    }
}
