using System.Globalization;
using System.Text.RegularExpressions;

namespace Beacon.Tests.Common;

/// <summary>
/// The tests run on EF Core 10 (net10.0) and EF Core 11 (net11.0), and the two write a few statements differently on
/// SQL Server. Expectations are written once, in EF Core 10's form, and pass through here.
/// </summary>
internal static partial class EfVersionSql
{
    private const string NoCountPrefix = "SET NOCOUNT OFF;";

    /// <summary>
    /// The statement itself: EF Core 11 sends a bulk update or delete on SQL Server after <c>SET NOCOUNT OFF;</c> in the
    /// same command, EF Core 10 sends the statement alone.
    /// </summary>
    public static string Statement(string commandText)
    {
        return commandText.StartsWith(NoCountPrefix, StringComparison.Ordinal)
            ? commandText[NoCountPrefix.Length..].TrimStart('\r', '\n')
            : commandText;
    }

    /// <summary>
    /// An expected SQL Server fragment as this EF Core version writes it: EF Core 11 writes a <c>??</c> chain over
    /// columns as nested <c>ISNULL</c>, EF Core 10 as one <c>COALESCE</c>.
    /// </summary>
    public static string OnSqlServer(string expected)
    {
#if NET11_0_OR_GREATER
        return ColumnCoalesce().Replace(expected, x =>
            x.Groups["rest"].Captures
                .Select(y => y.Value)
                .Aggregate(x.Groups["first"].Value, (inner, next) => $"ISNULL({inner}, {next})"));
#else
        return expected;
#endif
    }

    /// <summary>A price written as a double literal, as the decimal it reads as (0.6, not the double's binary expansion).</summary>
    public static decimal Decimal(double value)
    {
        return decimal.Parse(value.ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
    }

#if NET11_0_OR_GREATER
    [GeneratedRegex(@"COALESCE\((?<first>\[\w+\]\.\[\w+\])(?:, (?<rest>\[\w+\]\.\[\w+\]))+\)", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ColumnCoalesce();
#endif
}
