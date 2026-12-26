using Beacon.Core.Data.Entities.Projects;

namespace Beacon.Core.HostDocs;

/// <summary>
/// The stored form of an imported document's path that its lookups seek (<see cref="ProjectImportedDocument.CanonicalPath"/>).
/// Paths are compared with <see cref="StringComparer.OrdinalIgnoreCase"/>. Two paths it takes for the same always share this
/// form; a few it tells apart share it too (U+017F folds to S), and so may more under a database's collation. A lookup is
/// therefore a narrowing: its caller compares the paths it gets. No database folds case as .NET does, so the form is always
/// computed here, never in SQL.
/// </summary>
internal static class ImportedDocumentPath
{
    public static string Canonical(string path) => path.ToUpperInvariant();
}
