using System.Xml;

namespace Beacon.Core.KnowledgeSources.Uploads;

/// <summary>
/// The lists of a Word document: which marker each list paragraph shows. A paragraph names a numbering instance
/// (<c>num</c>) and a level; the instance names a definition (<c>abstractNum</c>) and may override a level's start value
/// (<c>lvlOverride/startOverride</c>) or the whole level (<c>lvlOverride/lvl</c>), which is read first. Instances of one
/// definition count on together, as in Word; an instance that overrides a level's start begins there at its first
/// paragraph of that level. A level starts again after a paragraph of a lower level, unless it says otherwise
/// (<c>lvlRestart</c>). The numbering is untrusted: only the first <see cref="MaxDefinitions"/> definitions and instances
/// and the levels 0 to <see cref="MaxLevel"/> are kept, the first of two with one id stays, and a number past
/// <see cref="MaxNumber"/> (the longest a Markdown list takes) or of an instance the document does not define is not told.
/// </summary>
internal sealed class WordNumbering
{
    internal const int MaxLevel = 8;

    internal const int MaxDefinitions = 10_000;

    internal const int MaxNumber = 999_999_999;

    private readonly Dictionary<string, Definition> _definitions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Instance> _instances = new(StringComparer.Ordinal);

    public static WordNumbering Read(WordDocumentPackage package, CancellationToken cancellationToken)
    {
        var numbering = new WordNumbering();
        using var reader = package.Numbering(cancellationToken);
        if (reader != null)
        {
            numbering.Read(package, reader, cancellationToken);
        }

        return numbering;
    }

    /// <summary>
    /// The marker of the next paragraph of a list, which counts it. Call once for every list paragraph the page shows, in
    /// the document's order, also for one that is not written as an item.
    /// </summary>
    public WordListMarker Next(string number, int level)
    {
        if (level is < 0 or > MaxLevel || !_instances.TryGetValue(number, out var instance))
        {
            return default;
        }

        instance.Definition ??= (instance.DefinitionId == null ? null : _definitions.GetValueOrDefault(instance.DefinitionId)) ?? new Definition();
        var counters = instance.Definition.Counters;
        if (instance.StartOverrides[level] is { } forced && !instance.Started[level])
        {
            counters[level] = forced;
        }
        else
        {
            counters[level] = counters[level] is { } last ? Math.Min(last + 1, MaxNumber + 1) : StartOf(instance, level);
        }

        instance.Started[level] = true;
        for (var deeper = level + 1; deeper <= MaxLevel; deeper++)
        {
            // Zero never restarts; otherwise the level named, counted from one, or any below it does.
            var after = LevelOf(instance, deeper)?.Restart;
            if (after == null || (after > 0 && level < after))
            {
                counters[deeper] = null;
            }
        }

        var value = counters[level];

        return new WordListMarker(LevelOf(instance, level)?.Format == "bullet", value <= MaxNumber ? value : null);
    }

    private void Read(WordDocumentPackage package, XmlReader reader, CancellationToken cancellationToken)
    {
        Definition? definition = null;
        Instance? instance = null;
        int? overridden = null;
        Level? level = null;
        while (package.Read(reader, cancellationToken))
        {
            if (reader.NodeType != XmlNodeType.Element || !WordDocumentConverter.IsWord(reader))
            {
                continue;
            }

            switch (reader.LocalName)
            {
                case "abstractNum":
                    (definition, instance, overridden, level) = (Add(_definitions, reader.GetAttribute("abstractNumId", reader.NamespaceURI)), null, null, null);
                    break;
                case "num":
                    (definition, instance, overridden, level) = (null, Add(_instances, reader.GetAttribute("numId", reader.NamespaceURI)), null, null);
                    break;
                case "abstractNumId" when instance != null:
                    instance.DefinitionId ??= WordStyles.Value(reader);
                    break;
                case "lvlOverride":
                    (overridden, level) = (LevelNumber(reader), null);
                    break;
                case "startOverride" when instance != null && overridden != null:
                    instance.StartOverrides[overridden.Value] ??= Start(reader);
                    break;
                case "lvl" when definition != null:
                    level = LevelNumber(reader) is { } own ? definition.Levels[own] ??= new Level() : null;
                    break;
                // The level the override names, whatever the level in it says of itself.
                case "lvl" when instance != null:
                    level = overridden == null ? null : instance.Levels[overridden.Value] ??= new Level();
                    break;
                case "start" when level != null:
                    level.Start ??= Start(reader);
                    break;
                case "numFmt" when level != null:
                    level.Format ??= WordStyles.Value(reader);
                    break;
                case "lvlRestart" when level != null:
                    level.Restart ??= WordStyles.Number(WordStyles.Value(reader));
                    break;
            }
        }
    }

    // Null for one that is not kept: without an id, a second one of its id, or one too many. What it holds is then not read.
    private static T? Add<T>(Dictionary<string, T> kept, string? id)
        where T : class, new()
    {
        if (id == null || kept.Count >= MaxDefinitions || kept.ContainsKey(id))
        {
            return null;
        }

        var added = new T();
        kept.Add(id, added);

        return added;
    }

    private static int? LevelNumber(XmlReader reader)
    {
        return WordStyles.Number(reader.GetAttribute("ilvl", reader.NamespaceURI)) is { } level and <= MaxLevel ? level : null;
    }

    // Held one past the largest number told, so that counting on never overflows.
    private static int? Start(XmlReader reader)
    {
        return WordStyles.Number(WordStyles.Value(reader)) is { } start ? Math.Min(start, MaxNumber + 1) : null;
    }

    private static Level? LevelOf(Instance instance, int level) => instance.Levels[level] ?? instance.Definition?.Levels[level];

    // A level that names no start begins at zero (ECMA-376 part 1, 17.9.25); one the document does not define at one, as a
    // list without any numbering is written.
    private static int StartOf(Instance instance, int level)
    {
        return instance.StartOverrides[level]
            ?? instance.Levels[level]?.Start
            ?? instance.Definition?.Levels[level]?.Start
            ?? (LevelOf(instance, level) == null ? 1 : 0);
    }

    private sealed class Definition
    {
        public Level?[] Levels { get; } = new Level?[MaxLevel + 1];

        /// <summary>The last number of each level; null before its first paragraph and after a restart.</summary>
        public int?[] Counters { get; } = new int?[MaxLevel + 1];
    }

    private sealed class Instance
    {
        public string? DefinitionId { get; set; }

        public Definition? Definition { get; set; }

        public Level?[] Levels { get; } = new Level?[MaxLevel + 1];

        public int?[] StartOverrides { get; } = new int?[MaxLevel + 1];

        public bool[] Started { get; } = new bool[MaxLevel + 1];
    }

    private sealed class Level
    {
        public int? Start { get; set; }

        public string? Format { get; set; }

        public int? Restart { get; set; }
    }
}

/// <summary>What a list paragraph shows before its text: a bullet, or its number; no number when it cannot be told.</summary>
internal readonly record struct WordListMarker(bool IsBullet, int? Number);
