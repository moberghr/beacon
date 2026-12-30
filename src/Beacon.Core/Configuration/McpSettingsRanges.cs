using System.Globalization;
using Beacon.Core.Data.Entities;
using Beacon.Core.Models;

namespace Beacon.Core.Configuration;

/// <summary>
/// The range every numeric MCP setting is saved in, on the global settings and a project's overrides alike (a project's
/// empty override is not checked: it inherits). A value below its minimum would turn its limit off or break what reads it
/// (a timeout of 0 cancels every statement at once, a concurrency of 0 refuses every call); 0 is allowed only where it
/// means "none" to its reader (a character budget, the value-grounding probes, overlapping sentences). A maximum is set
/// only where a larger value overflows where it is used, or, for the document chunk settings, makes every document
/// indexed afterwards cost many times its size. A deployment ceiling is no bound here: a value above it is clamped when
/// the settings are read, and the ceiling can change.
/// </summary>
internal static class McpSettingsRanges
{
    /// <summary>The largest row limit saved: one more row is read past it, which must still be an <c>int</c>.</summary>
    public const int MaxRowLimitMaximum = QueryExecutionOptions.MaxAllowedExecutionRows;

    /// <summary>The longest statement timeout saved, and the longest a stored one is read as: one hour.</summary>
    public const int StatementTimeoutSecondsMaximum = QueryExecutionOptions.MaxAllowedStatementTimeoutSeconds;

    /// <summary>The longest retention window saved, in days (a cutoff date is computed from it): 100 years.</summary>
    public const int LearningSignalRetentionDaysMaximum = 36_500;

    /// <summary>The largest plan-cost limit the stored column (precision 18, scale 2) holds.</summary>
    public const decimal MaxExplainCostMaximum = 9_999_999_999_999_999.99m;

    /// <summary>The longest global or project instruction saved: what its column holds.</summary>
    public const int GlobalInstructionMaxLength = 4_000;

    /// <summary>
    /// The most sentences one document chunk holds, saved and read: a chunk is embedded whole, and a longer one is past
    /// what an embedding model reads.
    /// </summary>
    public const int DocChunkWindowSentencesMaximum = 50;

    /// <summary>
    /// The most sentences two neighbouring chunks share, saved and read: one below the largest window. Each sentence is
    /// then stored at most <see cref="DocChunkWindowSentencesMaximum"/> times.
    /// </summary>
    public const int DocChunkOverlapSentencesMaximum = DocChunkWindowSentencesMaximum - 1;

    /// <summary>The most document chunks one retrieval returns, saved and read: they all go into one prompt.</summary>
    public const int DocChunkTopKMaximum = 50;

    private static readonly FieldRange[] Ranges =
    [
        new(nameof(McpSettingsData.MaxRowLimit), 1, MaxRowLimitMaximum),
        new(nameof(McpSettingsData.LearningAutoApproveThreshold), 0, 1),
        new(nameof(McpSettingsData.LearningInjectionBudgetChars), 0, null),
        new(nameof(McpSettingsData.LearningSignalRetentionDays), 1, LearningSignalRetentionDaysMaximum),
        new(nameof(McpSettingsData.SelfConsistencyCandidateCount), 1, null),
        new(nameof(McpSettingsData.ExemplarTopK), 1, null),
        new(nameof(McpSettingsData.LearningReplayMinFlips), 1, null),
        new(nameof(McpSettingsData.DocChunkWindowSentences), 1, DocChunkWindowSentencesMaximum, KeepsStored: true),
        new(nameof(McpSettingsData.DocChunkOverlapSentences), 0, DocChunkOverlapSentencesMaximum, KeepsStored: true),
        new(nameof(McpSettingsData.GlossaryTopK), 1, null),
        new(nameof(McpSettingsData.DocChunkTopK), 1, DocChunkTopKMaximum, KeepsStored: true),
        new(nameof(McpSettingsData.GoldenExemplarTopK), 1, null),
        new(nameof(McpSettingsData.GoldenExemplarBudgetChars), 0, null),
        new(nameof(McpSettingsData.ValueGroundingMaxProbes), 0, null),
        new(nameof(McpSettingsData.SelfConsistencyMinTables), 1, null),
        new(nameof(McpSettingsData.StatementTimeoutSeconds), 1, StatementTimeoutSecondsMaximum),
        new(nameof(McpSettingsData.MaxResultBytes), 1, null),
        new(nameof(McpSettingsData.MaxExplainCost), 0, MaxExplainCostMaximum),
        new(nameof(McpSettingsData.MaxConcurrentQueriesPerKey), 1, null)
    ];

    /// <summary>The fields that have a range, by name (the same on the global settings and a project's overrides).</summary>
    internal static IEnumerable<string> Fields => Ranges.Select(x => x.Field);

    /// <summary>
    /// Refuses the first numeric field of the global settings outside its range (<see cref="InvalidOperationException"/>).
    /// A document chunk setting above its maximum is left to <see cref="CheckAgainstStored(McpSettingsData, McpSettings?)"/>.
    /// </summary>
    public static void Check(McpSettingsData data)
    {
        foreach (var range in Ranges)
        {
            range.Check(Number(McpSettingFields.Named(range.Field).Get(data)));
        }
    }

    /// <summary>Refuses the first numeric override of a project outside its range; an empty override is not checked.</summary>
    public static void Check(McpProjectSettingsData data)
    {
        foreach (var range in Ranges)
        {
            range.Check(Number(McpSettingFields.Named(range.Field).GetOverride(data)));
        }
    }

    /// <summary>
    /// Refuses a document chunk setting above its maximum unless it is the value the stored row holds: the settings page
    /// sends every stored value back, so one stored before the maximum existed never blocks a save of other settings. It
    /// is read as the maximum either way (<c>McpSettingsProvider</c>).
    /// </summary>
    public static void CheckAgainstStored(McpSettingsData data, McpSettings? stored)
    {
        foreach (var range in Ranges.Where(x => x.KeepsStored))
        {
            var field = McpSettingFields.Named(range.Field);
            range.CheckAgainstStored(Number(field.Get(data)), stored == null ? null : Number(field.GetStored(stored)));
        }
    }

    /// <summary>As for the global settings, against the project's stored overrides.</summary>
    public static void CheckAgainstStored(McpProjectSettingsData data, McpProjectSettings? stored)
    {
        foreach (var range in Ranges.Where(x => x.KeepsStored))
        {
            var field = McpSettingFields.Named(range.Field);
            range.CheckAgainstStored(Number(field.GetOverride(data)), stored == null ? null : Number(field.GetStored(stored)));
        }
    }

    // A threshold that is not a finite number is outside every range; decimal holds every finite value in it exactly.
    private static decimal? Number(object? value)
    {
        return value switch
        {
            null => null,
            int x => x,
            decimal x => x,
            double x => double.IsFinite(x) && Math.Abs(x) < 1e15 ? (decimal)x : decimal.MinValue,
            _ => throw new InvalidOperationException($"An MCP setting of type {value.GetType().Name} has no range.")
        };
    }

    // KeepsStored: a value above the maximum is judged against the stored row, not refused outright.
    private sealed record FieldRange(
        string Field,
        decimal Minimum,
        decimal? Maximum,
        bool KeepsStored = false)
    {
        public void Check(decimal? value)
        {
            if (value is not { } number)
            {
                return;
            }

            if (number >= Minimum && (Maximum == null || number <= Maximum))
            {
                return;
            }

            if (KeepsStored && number > Maximum)
            {
                return;
            }

            throw Refusal();
        }

        public void CheckAgainstStored(decimal? value, decimal? stored)
        {
            if (value > Maximum && value != stored)
            {
                throw Refusal();
            }
        }

        private InvalidOperationException Refusal()
        {
            var allowed = Maximum is { } maximum
                ? $"between {Format(Minimum)} and {Format(maximum)}"
                : $"at least {Format(Minimum)}";

            return new InvalidOperationException($"{Field} must be {allowed}.");
        }

        private static string Format(decimal value) => value.ToString(CultureInfo.InvariantCulture);
    }
}
