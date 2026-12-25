using Microsoft.EntityFrameworkCore;

namespace Beacon.Core.Data;

/// <summary>
/// Text folded by the database. A comparison that ignores case folds both of its sides here, the stored column and the
/// caller's text alike, so one rule decides it: the database's own <c>lower()</c>, which under a C collation changes ASCII
/// letters only. Text folded in .NET and compared with a column folded in SQL can differ in every other letter.
/// </summary>
public static class StoredText
{
    // The client-side body serves in-memory queryables (test doubles); EF sends the call to the database instead, also
    // for a parameter, which it would otherwise fold in .NET.
    public static string Lower(string value) =>
        value.ToLowerInvariant();

    internal static void Register(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDbFunction(typeof(StoredText).GetMethod(nameof(Lower), [typeof(string)])!)
            .HasName("lower")
            .IsBuiltIn()
            .HasParameter("value")
            .PropagatesNullability();
    }
}
