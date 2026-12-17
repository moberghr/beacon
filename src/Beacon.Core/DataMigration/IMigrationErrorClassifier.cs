using Beacon.Core.Data.Enums;

namespace Beacon.Core.DataMigration;

/// <summary>
/// Tells what kind of failure a migration run's destination reported, from the engine's own error code (SQLSTATE or
/// error number) — never from a message. A connector package registers the classifier of its engine beside its
/// <see cref="IMigrationBulkWriter"/>; Core reports a classified failure in its own words, and a failure of any other kind,
/// or on an engine without a classifier, with its generic failure text.
/// </summary>
/// <remarks>
/// A classifier is registered as a singleton, keeps no state and never throws: an exception it cannot tell is
/// <see cref="MigrationErrorKind.Other"/>.
/// </remarks>
public interface IMigrationErrorClassifier
{
    /// <summary>The destination engine this classifier serves.</summary>
    DatabaseEngineType Engine { get; }

    /// <summary>
    /// The kind of <paramref name="ex"/>, read from the first error of the engine's driver found in it or the exceptions it
    /// wraps (<see cref="Exception.InnerException"/>); <see cref="MigrationErrorKind.Other"/> when none is of a known kind.
    /// </summary>
    MigrationErrorKind Classify(Exception ex);
}

/// <summary>What a migration run's destination failure was, as far as the run reports it.</summary>
public enum MigrationErrorKind
{
    /// <summary>Any other failure, or one that could not be told.</summary>
    Other = 0,

    /// <summary>The destination table (or its schema) does not exist.</summary>
    MissingTable,

    /// <summary>A column the rows carry does not exist in the destination table.</summary>
    MissingColumn,

    /// <summary>The destination could not be connected to or signed in to, or the connection was lost.</summary>
    ConnectionFailure
}
