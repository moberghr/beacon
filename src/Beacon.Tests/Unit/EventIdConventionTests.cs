using System.Text.RegularExpressions;
using FluentAssertions;
using NUnit.Framework;

namespace Beacon.Tests.Unit;

/// <summary>
/// Every log event id declared in <c>src/</c> has a number of its own, so a host can filter and alert on the number
/// alone. The scan reads ids written as a literal number: an <c>EventId</c> field or property, <c>new EventId(…)</c> and
/// <c>[LoggerMessage]</c>.
/// </summary>
[TestFixture]
public class EventIdConventionTests
{
    private static readonly Regex Declaration = new(
        @"\bEventId\s+\w+\s*(?:\{[^}]*\}\s*)?(?:=>|=)\s*new\s*\(\s*(?<id>\d[\d_]*)" +
        @"|\bnew\s+(?:[\w.]+\.)?EventId\s*\(\s*(?<id>\d[\d_]*)" +
        @"|\[LoggerMessage\s*\(\s*(?:[^\]""]*?\bEventId\s*=\s*)?(?<id>\d[\d_]*)",
        RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(5));

    [Test]
    public void EveryEventId_HasANumberOfItsOwn()
    {
        var root = RepositoryRoot();
        var declared = new List<(int Id, string Place)>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.StartsWith("src/Beacon.Tests/") || relative.Contains("/obj/") || relative.Contains("/bin/"))
            {
                continue;
            }

            var text = File.ReadAllText(file);
            declared.AddRange(DeclaredIds(text).Select(x => (x.Id, $"{relative}:{x.Line}")));
        }

        var duplicates = declared
            .GroupBy(x => x.Id)
            .Where(x => x.Count() > 1)
            .Select(x => $"{x.Key}: {string.Join(", ", x.Select(y => y.Place))}")
            .ToList();

        declared.Should().HaveCountGreaterThan(50, "the scan reads every declared event id");
        string.Join("\n", duplicates).Should().BeEmpty("two log events that share a number cannot be told apart by it; give the newer one a free number");
    }

    [Test]
    public void TheScan_FindsEveryLiteralForm()
    {
        var source = """
            public static readonly EventId A = new(1, "A");
            private static EventId B => new(2, "B");
            internal static readonly EventId C =
                new(3, "C");
            logger.Log(LogLevel.Error, new EventId(4, "D"), "d");
            [LoggerMessage(EventId = 5, Level = LogLevel.Error, Message = "e")]
            [LoggerMessage(6, LogLevel.Error, "f")]
            [LoggerMessage(Level = LogLevel.Error, EventId = 7, Message = "g")]
            public static readonly EventId H = new EventId(8, "H");
            [LoggerMessage(Level = LogLevel.Error, Message = "no id 9")]
            public int MaxEventId { get; } = 10;
            """;

        DeclaredIds(source).Should().Equal((1, 1), (2, 2), (3, 3), (4, 5), (5, 6), (6, 7), (7, 8), (8, 9));
    }

    private static List<(int Id, int Line)> DeclaredIds(string text) =>
        Declaration.Matches(text)
            .Select(x => (int.Parse(x.Groups["id"].Value.Replace("_", "")), text.Take(x.Index).Count(y => y == '\n') + 1))
            .ToList();

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Beacon.slnx")))
        {
            directory = directory.Parent;
        }

        directory.Should().NotBeNull("the tests run inside the repository");

        return directory!.FullName;
    }
}
