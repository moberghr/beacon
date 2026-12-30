namespace Beacon.Core.HostDocs;

/// <summary>
/// The name of an imported document that is unique in its project: its source key, <c>#</c> and its path
/// (<c>push:13#readme.md</c>, <c>docs:dir:docs/wiki#readme.md</c>), since a path is unique only within its source. In the
/// key <c>#</c> is written <c>%23</c> and <c>%</c> is written <c>%25</c>, so the first <c>#</c> always ends the key and no
/// two documents share a name. The MCP tools show it and <c>get_documentation</c> reads it; both parts can be text from
/// an external system, so it is rendered on one line like the path (§1.17).
/// </summary>
internal static class ImportedDocumentName
{
    private const char Separator = '#';

    public static string Of(string sourceKey, string path)
    {
        return sourceKey.Replace("%", "%25").Replace("#", "%23") + Separator + path;
    }

    /// <summary>The source key and path <paramref name="name"/> holds; null for text without both parts.</summary>
    public static (string SourceKey, string Path)? Parse(string name)
    {
        var separator = name.IndexOf(Separator);
        if (separator <= 0 || separator == name.Length - 1)
        {
            return null;
        }

        return (name[..separator].Replace("%23", "#").Replace("%25", "%"), name[(separator + 1)..]);
    }
}
