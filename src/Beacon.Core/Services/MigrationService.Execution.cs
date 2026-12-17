using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Beacon.Core.Data.Entities.DataMigration;
using Beacon.Core.Data.Enums;
using Beacon.Core.DataMigration;
using Beacon.Core.Helpers;
using Beacon.Core.Models;
using Beacon.Core.Models.DataMigration;
using Beacon.Core.Models.Queries;

namespace Beacon.Core.Services;

internal partial class MigrationService
{
    private async Task<ValidationResult> ValidateMigrationJobRequest(CreateMigrationJobRequest request, CancellationToken cancellationToken)
    {
        var errors = new List<string>();

        // Basic validation
        if (string.IsNullOrWhiteSpace(request.Name))
            errors.Add("Name is required");

        if (string.IsNullOrWhiteSpace(request.QueryText))
            errors.Add("Query text is required");

        if (string.IsNullOrWhiteSpace(request.DestinationTable))
            errors.Add("Destination table is required");

        var settingsRefusal = MigrationJobSettings.Refusal(
            request.Mode,
            request.Schedule,
            request.MaxRetries,
            request.TimeoutMinutes,
            request.ValidateBeforeExecution);
        if (settingsRefusal != null)
        {
            errors.Add(settingsRefusal);
        }

        // The source SQL and the destination table are checked on every run, before anything is written, not at creation.

        var queryValidated = !string.IsNullOrWhiteSpace(request.QueryText);
        var destinationValidated = !string.IsNullOrWhiteSpace(request.DestinationTable);

        return new ValidationResult(!errors.Any(), errors, queryValidated, destinationValidated);
    }

    private async Task<ExecuteMigrationJobResponse> ExecuteMigrationInternal(
        MigrationJob migrationJob,
        MigrationExecutionHistory execution,
        ExecuteMigrationJobRequest request,
        MigrationRunProgress progress,
        CancellationToken cancellationToken)
    {
        var warnings = new List<string>();

        try
        {
            // The steps the job's access was decided on: JSON steps, or plain SQL on the job's source
            var querySteps = MigrationQuerySteps.Parse(migrationJob.DataSourceId, migrationJob.QueryText);

            if (!querySteps.Any())
            {
                throw new InvalidOperationException("No query steps found in migration job");
            }

            // The steps to run, in-process: no query is stored to run them
            var queryData = new QueryData
            {
                Name = $"Migration-{migrationJob.Name}",
                Description = migrationJob.Description,
                Steps = querySteps
            };

            // Read the source through the query path (the gate, the read-only provider path), within the migration's own row
            // budget (Beacon:Migrations:MaxRows): a larger source fails the run here, before anything is written.
            var parameters = request.Parameters?.Select(kvp => new ParameterValue
            {
                Name = kvp.Key,
                Value = kvp.Value?.ToString() ?? ""
            }).ToList() ?? new List<ParameterValue>();

            var queryResult = await previewService.ExecuteTemporaryQueryPreview(queryData, parameters, _options.MaxRows, cancellationToken);

            // Nothing is written from a source read that failed or ran out of time, in any step or in the final query: a
            // timed-out read has no rows, and writing them would empty the destination in Truncate mode.
            if (queryResult == null
                || !queryResult.Success
                || queryResult.StepResults.Any(x => !x.Success)
                || queryResult.FinalResult is not { AllRecords: not null, TimedOut: false })
            {
                var reason = queryResult?.FinalResult?.TimedOut == true ? "the source query timed out" : queryResult?.ErrorMessage;

                throw new InvalidOperationException($"Source query execution failed: {reason ?? "no result"}");
            }

            var sourceData = queryResult.FinalResult.AllRecords;
            var sourceRowsRead = sourceData.Count;

            // Get destination data source for data insertion
            await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
            var destinationDataSource = await context.DataSources
                .Where(ds => ds.Id == migrationJob.DestinationDataSourceId)
                .FirstOrDefaultAsync(cancellationToken);

            if (destinationDataSource == null)
            {
                throw new InvalidOperationException("Destination data source not found");
            }

            // Convert to concrete Dictionary type and apply transformation if specified
            var sourceDataDict = sourceData.Select(d => d.ToDictionary(kvp => kvp.Key, kvp => kvp.Value)).ToList();
            var transformedData = ApplyTransformation(sourceDataDict, migrationJob.TransformationScript);

            // Every row is written in one transaction: the run either completes or fails as a whole, so no row is skipped or
            // failed on its own.
            var rowsWritten = await ExecuteDestinationOperation(
                destinationDataSource,
                migrationJob.DestinationTable,
                transformedData,
                migrationJob.Mode,
                migrationJob.Id,
                progress,
                cancellationToken);

            logger.LogInformation("Migration execution completed: {SourceRows} read, {DestinationRows} written", sourceRowsRead, rowsWritten);

            return new ExecuteMigrationJobResponse(
                execution.Id,
                MigrationStatus.Completed,
                sourceRowsRead,
                rowsWritten,
                ExecutionDuration: TimeSpan.FromMilliseconds(queryResult.TotalExecutionTimeMs),
                Warnings: warnings
            );
        }
        catch (Exception ex)
        {
            logger.LogError("Migration execution failed ({Failure})", FailureCodes.Describe(ex));
            throw;
        }
    }

    private List<Dictionary<string, object?>> ApplyTransformation(List<Dictionary<string, object?>> sourceData, string? transformationScript)
    {
        if (string.IsNullOrWhiteSpace(transformationScript))
        {
            return sourceData;
        }

        // Server-side row transformation via the `@result` substitution syntax is not
        // wired up in this release. Reject explicitly so callers learn at job-validation
        // time instead of silently shipping un-transformed rows.
        throw new BeaconException(
            "Migration transformation scripts are not yet supported. Leave the transformation script empty.");
    }

    private async Task<int> ExecuteDestinationOperation(
        Data.Entities.DataSource destinationDataSource,
        string destinationTable,
        List<Dictionary<string, object?>> data,
        MigrationMode mode,
        int migrationJobId,
        MigrationRunProgress progress,
        CancellationToken cancellationToken)
    {
        if (!destinationDataSource.DatabaseEngineType.HasValue)
            throw new BeaconException($"Destination data source {destinationDataSource.Id} is not a database type");

        var databaseEngineType = destinationDataSource.DatabaseEngineType.Value;

        // Before anything decrypts the destination's credentials: the engine's writer must be registered by its connector
        // package. Its error classifier, when it registers one, tells a destination failure by the engine's error code.
        var writer = writers.Require(databaseEngineType);
        var classifier = writers.ClassifierOf(databaseEngineType);

        // Every identifier is validated before the destination is connected to (§1.10).
        var (schema, table) = ParseSchemaAndTableName(destinationTable);
        if (schema != null)
        {
            SqlIdentifierGuard.Validate(schema, "schema");
        }

        SqlIdentifierGuard.Validate(table, "table");

        // SQL Server would resolve an unqualified name through the login's default schema; the run writes into dbo, as it
        // always has, so the existence check, the key lookup and the writer all name the same table.
        if (schema == null && databaseEngineType == DatabaseEngineType.MSSQL)
        {
            schema = "dbo";
        }

        var rows = MigrationRowsOf(data);

        DbConnection? connection = null;
        DbTransaction? transaction = null;
        var lockHeld = false;

        try
        {
            // Create database connection based on engine type
            connection = CreateDatabaseConnection(destinationDataSource);
            await connection.OpenAsync(cancellationToken);

            // One transaction for the run: the table is resolved, checked and written inside it.
            transaction = await connection.BeginTransactionAsync(cancellationToken);

            // The job's destination lock, held for the whole write and taken without waiting: a run whose claim went stale
            // while another run of the job started cannot write alongside it.
            if (!await MigrationRunLock.TryAcquireAsync(connection, transaction, databaseEngineType, migrationJobId, cancellationToken))
            {
                logger.LogWarning("Migration job {MigrationJobId} wrote nothing: its destination lock is held by another run", migrationJobId);
                throw new MigrationRunFailedException(DestinationBusyMessage, DestinationBusyReason);
            }

            lockHeld = true;

            // PostgreSQL finds an unqualified name on the connection's search_path: it is resolved there once, so the existence
            // check, the key lookup and the writer all name the same table, never a same-named one in another schema.
            if (schema == null && databaseEngineType == DatabaseEngineType.PostgreSQL)
            {
                schema = await ResolvePostgreSqlSchemaAsync(connection, transaction, table, cancellationToken);
            }

            // Validate destination table exists
            await ValidateDestinationTable(connection, transaction, schema, table, databaseEngineType, cancellationToken);

            try
            {
                // Upsert matches rows by the table's primary key, read inside the run's transaction; a table without one,
                // or a lookup that fails, fails the run instead of inserting duplicates. With no rows there is nothing to
                // match, so nothing is read or written.
                IReadOnlyList<string> keyColumns = mode == MigrationMode.Upsert && rows.Rows.Count > 0
                    ? await RequirePrimaryKey(connection, transaction, schema, table, rows, databaseEngineType, cancellationToken)
                    : [];

                var target = new MigrationWriteTarget(connection, transaction, schema, table, Constants.Migration.BulkCopyTimeoutSeconds);
                var rowsWritten = await WriteThroughAsync(writer, target, rows, mode, keyColumns, cancellationToken);

                // Not cancelled once started (by the caller or the run's timeout): the outcome is what the commit did. A
                // commit that fails leaves it unknown whether the rows were written, so the run says so and nothing is rolled
                // back or retried.
                progress.CommitStarted = true;
                try
                {
                    await transaction.CommitAsync(CancellationToken.None);
                }
                catch (Exception ex)
                {
                    logger.LogError("The destination's commit of migration job {MigrationJobId} could not be confirmed ({Failure})", migrationJobId, FailureCodes.Describe(ex));
                    throw new MigrationRunFailedException(CommitUnknownMessage, CommitUnknownReason, ex);
                }

                logger.LogInformation("Destination operation completed for table {Table}: {Mode} mode, {Written} written",
                    destinationTable, mode, rowsWritten);

                return rowsWritten;
            }
            catch (Exception ex) when (ex is not MigrationRunFailedException)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                throw new InvalidOperationException($"Failed to execute {mode} operation on table '{destinationTable}': {FailureText(ex, DestinationNames(schema, table, rows))}", ex);
            }
        }
        catch (Exception ex) when (ex is not MigrationRunFailedException
            && ClassifiedFailure(classifier, ex, destinationDataSource.Name, destinationTable) is { } classified)
        {
            throw new InvalidOperationException(classified, ex);
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            throw new InvalidOperationException($"Database operation failed for table '{destinationTable}': {FailureText(ex, DestinationNames(schema, table, rows))}", ex);
        }
        finally
        {
            transaction?.Dispose();
            if (lockHeld)
            {
                await ReleaseRunLockAsync(connection!, databaseEngineType, migrationJobId);
            }

            if (connection != null)
            {
                await connection.CloseAsync();
                await connection.DisposeAsync();
            }
        }
    }

    // What a run reports for a destination failure the engine's classifier told by its error code: Beacon's words, never the
    // driver's message (§1.11). Null for any other failure, or on an engine without a classifier, which keeps the generic
    // text.
    private static string? ClassifiedFailure(IMigrationErrorClassifier? classifier, Exception ex, string dataSourceName, string destinationTable)
    {
        return classifier?.Classify(ex) switch
        {
            MigrationErrorKind.MissingTable =>
                $"Destination table '{destinationTable}' does not exist in database '{dataSourceName}'",
            MigrationErrorKind.MissingColumn =>
                $"A column of the source rows does not exist in destination table '{destinationTable}'. The source query's column names must match the table's.",
            MigrationErrorKind.ConnectionFailure =>
                $"Unable to connect to destination database '{dataSourceName}', or the connection was lost during the run.",
            _ => null
        };
    }

    // A session lock (MySQL) is released once the transaction ended; a failed release ends with the session, which the
    // connection's close ends (a pooled connection is reset before reuse).
    private async Task ReleaseRunLockAsync(DbConnection connection, DatabaseEngineType engine, int migrationJobId)
    {
        try
        {
            await MigrationRunLock.ReleaseAsync(connection, engine, migrationJobId);
        }
        catch (Exception ex)
        {
            logger.LogWarning("The destination lock of migration job {MigrationJobId} could not be released ({Failure})", migrationJobId, FailureCodes.Describe(ex));
        }
    }
}
