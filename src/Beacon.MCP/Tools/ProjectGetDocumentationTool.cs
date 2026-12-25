using System.ComponentModel;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Beacon.AI.Services;
using Beacon.AI.Services.Documentation;
using Beacon.AI.Services.Knowledge;
using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Beacon.Core.Helpers;
using Beacon.Core.HostDocs;
using Beacon.Core.Services;
using Beacon.MCP.Services;

namespace Beacon.MCP.Tools;

[McpServerToolType]
internal sealed class ProjectGetDocumentationTool(
    IKnowledgeGraphService knowledgeGraph,
    IProjectDocumentationService documentationService,
    IDbContextFactory<BeaconContext> contextFactory,
    IProjectContext projectContext,
    IDocumentAudienceResolver audiences,
    IMcpSettingsProvider settingsProvider,
    McpToolCallRecorder recorder)
{
    internal const int ConciseCharBudget = 8000;
    internal const int MaxListedImportedDocuments = 500;

    // How many documents an ambiguous path or title is answered with.
    private const int MaxNamedCandidates = 10;

    /// <summary>The label of the data block a knowledge source's page body is rendered in (§1.17).</summary>
    internal const string KnowledgeSourcePageLabel = "knowledge source page";

    private const string ConciseNotice = "\n\n_Truncated (concise). Pass response_format: \"detailed\" for the full document._\n";

    // The most a UTF-16 unit can take in the JSON string the SDK sends (a \uXXXX escape), the bound ToolHelper.WithinByteBudget counts by.
    private const int MaxEscapedBytesPerChar = 6;

    private const string PageTextDoesNotFitNotice = "_The page text does not fit the result size limit._\n";

    [ServesImportedDocuments]
    [McpServerTool(Name = "get_documentation", Title = "Get Documentation", ReadOnly = true, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Get documentation for the project, a specific data source, a specific table/endpoint, or a host-imported document. Includes schema details, relationships, code references, quality scores, and lineage. The project-level response also lists the documents the host application ships (title + name); pass document=<name> to read one.")]
    public async Task<CallToolResult> ExecuteAsync(
        [Description("Optional. Specify project if your API key has access to multiple projects.")]
        int? project_id = null,
        [Description("Optional. Get documentation for a specific data source by name.")]
        string? datasource_name = null,
        [Description("Optional. Table name or API endpoint to get detailed documentation.")]
        string? table_name = null,
        [Description("Optional. Schema name or API tag to narrow scope.")]
        string? schema_name = null,
        [Description("'concise' (summary sections) or 'detailed' (everything). Project-level export defaults to concise; table-level and document-level default to detailed.")]
        string? response_format = null,
        [Description("Optional. Name of an imported document (source key#path), as listed by the project-level response or returned by search. Its path or exact title works too while no other document shares it; otherwise the answer is an error naming the candidates. Returns that document in full.")]
        string? document = null,
        [Description(ToolHelper.AudienceDescription)]
        string? audience = null,
        CancellationToken cancellationToken = default)
    {
        // Written by McpAuditCallToolFilter after the tool returns or throws (§1.7).
        recorder.Start("get_documentation", projectContext.UserId, datasource_name ?? table_name);

        string? format = null;
        if (!string.IsNullOrEmpty(response_format))
        {
            format = response_format.ToLowerInvariant();
            if (format != "concise" && format != "detailed")
            {
                var validationError = "response_format must be 'concise' or 'detailed'.";
                recorder.Fail(validationError);
                return ToolHelper.Error(validationError);
            }
        }

        var resolveError = ToolHelper.ResolveProjectId(projectContext, "get_documentation", project_id, out var projectId);
        if (resolveError != null)
        {
            recorder.Fail(resolveError);
            return ToolHelper.Error(resolveError);
        }

        recorder.WithProject(projectId);

        var audienceError = ToolHelper.ResolveAudience(audiences, audience, out var served);
        if (audienceError != null)
        {
            recorder.Fail(audienceError);
            return ToolHelper.Error(audienceError);
        }

        // An audience served imported documents only reads one of them or their list: not generated documentation, and not
        // whether there is any.
        if (served.DocumentsOnly
            && (!string.IsNullOrEmpty(datasource_name) || !string.IsNullOrEmpty(table_name) || !string.IsNullOrEmpty(schema_name)))
        {
            recorder.Fail(ToolHelper.DocumentsOnlyMessage);
            return ToolHelper.Error(ToolHelper.DocumentsOnlyMessage);
        }

        var maxResultBytes = (await settingsProvider.GetEffectiveSettingsAsync(projectId, cancellationToken)).MaxResultBytes;

        // No McpSignalService call here (audit-only) — see GetContextTool for the full rationale.
        if (!string.IsNullOrWhiteSpace(document))
        {
            if (!string.IsNullOrEmpty(datasource_name) || !string.IsNullOrEmpty(table_name))
            {
                const string conflict = "Pass either document or datasource_name/table_name, not both.";
                recorder.WithParameters(document).Fail(conflict);
                return ToolHelper.Error(conflict);
            }

            var (documentText, documentError) = await GetImportedDocumentAsync(projectId, document, served, (format ?? "detailed") == "concise", maxResultBytes, cancellationToken);
            recorder.WithParameters(document);
            if (documentError != null)
            {
                recorder.Fail(documentError);
                return ToolHelper.Error(documentError);
            }

            recorder.Succeed();
            return ToolHelper.Success(ToolHelper.WithinByteBudget(documentText!, maxResultBytes));
        }

        // If no data source specified, return full project documentation
        if (string.IsNullOrEmpty(datasource_name) && string.IsNullOrEmpty(table_name))
        {
            // The full project export can be very large — concise is the project-level default.
            var concise = (format ?? "concise") == "concise";
            var docResult = served.DocumentsOnly
                ? await GetDocumentListingAsync(projectId, served, cancellationToken)
                : await GetProjectDocumentationAsync(projectId, concise, served, cancellationToken);
            recorder.WithParameters(null).Succeed();
            return ToolHelper.Success(ToolHelper.WithinByteBudget(docResult, maxResultBytes));
        }

        // Resolve data source
        int? dsId = null;
        if (!string.IsNullOrEmpty(datasource_name))
        {
            var (resolvedId, nameError) = await ToolHelper.ResolveDataSourceByNameAsync(contextFactory, projectId, datasource_name, cancellationToken);
            if (nameError != null)
            {
                recorder.WithParameters(datasource_name).Fail(nameError);
                return ToolHelper.Error(nameError);
            }

            dsId = resolvedId;
        }

        // If we have a table name but no data source, try to find which data source has that table
        if (dsId == null && !string.IsNullOrEmpty(table_name))
        {
            dsId = await FindDataSourceForTableAsync(projectId, table_name, schema_name, cancellationToken);
            if (dsId == null)
            {
                var tableError = $"Could not find table '{table_name}' in any data source of this project.";
                recorder.WithParameters(table_name).Fail(tableError);
                return ToolHelper.Error(tableError);
            }
        }

        if (dsId == null)
        {
            const string unresolvedError = "Could not resolve data source.";
            recorder.Fail(unresolvedError);
            return ToolHelper.Error(unresolvedError);
        }

        // Table- and data-source-level docs are bounded — detailed is the default there.
        var includeDetailSections = (format ?? "detailed") == "detailed";

        string result;
        if (!string.IsNullOrEmpty(table_name))
        {
            var (resolvedSchema, isApi) = await ResolveSchemaAndTypeAsync(dsId.Value, cancellationToken);
            if (string.IsNullOrEmpty(schema_name))
                schema_name = resolvedSchema;
            result = await GetTableDocumentationAsync(dsId.Value, projectId, schema_name, table_name, isApi, includeDetailSections, cancellationToken);
        }
        else
        {
            result = await GetDataSourceDocumentationAsync(dsId.Value, projectId, includeDetailSections, cancellationToken);
        }

        recorder.WithDataSource(dsId).Succeed();
        return ToolHelper.Success(ToolHelper.WithinByteBudget(result, maxResultBytes));
    }

    private async Task<int?> FindDataSourceForTableAsync(int projectId, string tableName, string? schemaName, CancellationToken ct)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        var projectDsIds = await context.ProjectDataSources
            .WhereReadable()
            .Where(pds => pds.ProjectId == projectId)
            .Select(pds => pds.DataSourceId)
            .ToListAsync(ct);

        var query = context.DatabaseMetadata
            .Where(m => projectDsIds.Contains(m.DataSourceId))
            .Where(m => m.TableName.ToLower() == tableName.ToLower());

        if (!string.IsNullOrEmpty(schemaName))
            query = query.Where(m => m.SchemaName == schemaName);

        return await query.Select(m => (int?)m.DataSourceId).FirstOrDefaultAsync(ct);
    }

    private async Task<(string Schema, bool IsApi)> ResolveSchemaAndTypeAsync(int dataSourceId, CancellationToken ct)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        var ds = await context.DataSources
            .Where(d => d.Id == dataSourceId)
            .Select(d => new { d.DataSourceType, d.DatabaseEngineType })
            .FirstOrDefaultAsync(ct);

        var isApi = ds?.DataSourceType == DataSourceType.Api;
        var schema = isApi ? "default" : ds?.DatabaseEngineType switch
        {
            DatabaseEngineType.MSSQL or DatabaseEngineType.AzureSynapse => "dbo",
            _ => "public"
        };

        return (schema, isApi);
    }

    private async Task<string> GetProjectDocumentationAsync(int projectId, bool concise, DocumentAudienceScope served, CancellationToken ct)
    {
        var markdown = await documentationService.ExportLatestToMarkdownAsync(projectId, ct);

        await using var context = await contextFactory.CreateDbContextAsync(ct);
        var imported = await ImportedDocumentQueries.ListForProject(context, projectId, served)
            .Take(MaxListedImportedDocuments + 1)
            .ToListAsync(ct);

        if (markdown == null)
        {
            return imported.Count == 0
                ? "No documentation has been generated for this project yet. Use the Beacon UI to generate project documentation."
                : "No AI-generated documentation exists for this project yet.\n\n" + FormatImportedDocumentListing(imported);
        }

        var export = concise ? TruncateForConcise(markdown) : markdown;

        return imported.Count == 0 ? export : export.TrimEnd('\n') + "\n\n" + FormatImportedDocumentListing(imported);
    }

    private async Task<string> GetDocumentListingAsync(int projectId, DocumentAudienceScope served, CancellationToken ct)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        var imported = await ImportedDocumentQueries.ListForProject(context, projectId, served)
            .Take(MaxListedImportedDocuments + 1)
            .ToListAsync(ct);

        return imported.Count == 0
            ? "This project has no imported documents for this audience."
            : FormatImportedDocumentListing(imported);
    }

    /// <summary>
    /// The "Imported documents" block appended to the project-level response: one line per document (title + name, and
    /// a knowledge source's page link), capped at <see cref="MaxListedImportedDocuments"/>. Internal for unit tests.
    /// </summary>
    internal static string FormatImportedDocumentListing(IReadOnlyList<ImportedDocumentSummary> documents)
    {
        var shown = documents
            .Take(MaxListedImportedDocuments)
            .ToList();

        var text = "## Imported documents\n\n";
        text += "Documents shipped by the host application. Read one with get_documentation and `document: \"<name>\"`.\n\n";
        foreach (var item in shown)
        {
            text += ImportedDocumentListingLine(item);
        }

        if (documents.Count > shown.Count)
        {
            text += $"\n_More than {MaxListedImportedDocuments} documents — use search to find the rest._\n";
        }

        return text;
    }

    /// <summary>
    /// One document's line in an imported-documents listing (this tool's and <c>get_context</c>'s): its title and its name
    /// (<see cref="ImportedDocumentName"/>). A knowledge source's document is external text, so its title is rendered on one
    /// line too, followed by its page link when that is an https one.
    /// </summary>
    internal static string ImportedDocumentListingLine(ImportedDocumentSummary document)
    {
        var name = ShownName(document.SourceKey, document.Path);
        if (document.KnowledgeSourceId == null)
        {
            return $"- {document.Title} — {name}\n";
        }

        var link = ImportedDocumentSource.LinkOf(document.SourceUrl);
        var source = link == null ? "" : $" — source: {PromptData.OneLine(link)}";

        return $"- {PromptData.OneLine(document.Title)} — {name}{source}\n";
    }

    // Resolves by name first, then by path, then by title, each exactly before ignoring case. A path is unique only within
    // its source, so what several documents share is an error naming them, never a guess. Project-scoped: another
    // project's documents never match, and are never named.
    private async Task<(string? Text, string? Error)> GetImportedDocumentAsync(int projectId, string document, DocumentAudienceScope served, bool concise, int maxResultBytes, CancellationToken ct)
    {
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        var matches = await ImportedDocumentQueries.ByPathOrTitle(context, projectId, document, served)
            .Take(MaxNamedCandidates + 1)
            .ToListAsync(ct);

        if (matches.Count == 0)
        {
            return (null, $"No imported document with path or title '{PromptData.OneLine(document)}' in this project. Call get_documentation without arguments to list them.");
        }

        var candidates = BestMatches(matches, document.Trim());
        if (candidates.Count > 1)
        {
            // A pushed document's path and title are external text (§1.17), and an error answer carries no data notice.
            var names = string.Join(", ", candidates
                .Take(MaxNamedCandidates)
                .Select(x => ShownName(x.SourceKey, x.Path)));
            var more = candidates.Count > MaxNamedCandidates ? " and more" : "";

            return (null, $"Several imported documents match '{PromptData.OneLine(document)}': {names}{more}. Pass one of these names as document instead.");
        }

        return (FormatImportedDocument(candidates[0], concise, maxResultBytes), null);
    }

    // The matches of the strongest kind: by name, by path, else by title.
    private static List<ImportedDocumentContent> BestMatches(List<ImportedDocumentContent> matches, string document)
    {
        var name = ImportedDocumentName.Parse(document);

        return matches
            .GroupBy(x => MatchKind(x, document, name))
            .OrderBy(x => x.Key)
            .First()
            .ToList();
    }

    private static int MatchKind(ImportedDocumentContent match, string document, (string SourceKey, string Path)? name)
    {
        if (name is var (sourceKey, path))
        {
            if (match.SourceKey == sourceKey && match.Path == path)
            {
                return 0;
            }

            if (SameText(match.SourceKey, sourceKey) && SameText(match.Path, path))
            {
                return 1;
            }
        }

        if (match.Path == document)
        {
            return 2;
        }

        return SameText(match.Path, document) ? 3 : 4;
    }

    private static bool SameText(string left, string right) => left.ToLowerInvariant() == right.ToLowerInvariant();

    // What get_documentation reads the document by, as one line of data in a code span.
    private static string ShownName(string sourceKey, string path) =>
        MarkdownCode.Span(PromptData.OneLine(ImportedDocumentName.Of(sourceKey, path)));

    /// <summary>
    /// One imported document in full. A host document is rendered as it always was. A knowledge source's document is text
    /// from the external system (§1.17): its title, path and source key are rendered on one line each, a line with its page
    /// link (only an https one), version and last-modified time follows the header, and its page body is one data block
    /// (<see cref="KnowledgeSourcePageLabel"/>). The body is cut before it is fenced — to the concise budget, and so the
    /// whole answer fits <paramref name="maxBytes"/> (the result size limit) — so no cut can drop the block's closing marker.
    /// </summary>
    internal static string FormatImportedDocument(ImportedDocumentContent document, bool concise, int maxBytes = int.MaxValue)
    {
        if (document.KnowledgeSourceId != null)
        {
            return FormatKnowledgeSourceDocument(document, concise, maxBytes);
        }

        var text = $"# {document.Title}\n\n"
            + $"**Imported document:** `{document.Path}` (source: {document.SourceKey}, imported {document.ImportedTime:yyyy-MM-dd HH:mm} UTC)\n\n"
            + document.Content.TrimEnd('\n') + "\n";

        return concise ? TruncateForConcise(text) : text;
    }

    /// <summary>
    /// Concise project-level export: cut the markdown at the last line boundary within the first
    /// <see cref="ConciseCharBudget"/> chars and say so explicitly. Documents that already fit are
    /// returned unchanged — the notice only appears when content was actually dropped.
    /// Internal for unit tests (InternalsVisibleTo Beacon.Tests).
    /// </summary>
    internal static string TruncateForConcise(string markdown)
    {
        var kept = CutAtLineBoundary(markdown, ConciseCharBudget);

        return kept == null ? markdown : kept + ConciseNotice;
    }

    // Documentation and code references come from the resolved (pinned) project only, even on a shared data source.
    private async Task<string> GetTableDocumentationAsync(int dataSourceId, int projectId, string schemaName, string tableName, bool isApi, bool includeDetailSections, CancellationToken ct)
    {
        var knowledgeTask = knowledgeGraph.GetTableKnowledgeAsync(dataSourceId, projectId, schemaName, tableName, ct);

        // Concise omits the lineage section entirely, so skip the lookup as well.
        var lineageTask = includeDetailSections
            ? knowledgeGraph.GetLineageAsync(dataSourceId, projectId, schemaName, tableName, ct)
            : null;

        var knowledge = await knowledgeTask;
        var lineage = lineageTask != null ? await lineageTask : null;

        return isApi
            ? FormatApiEndpointDocumentation(knowledge, lineage, includeDetailSections)
            : FormatTableDocumentation(knowledge, lineage, includeDetailSections);
    }

    private static string FormatApiEndpointDocumentation(TableKnowledge knowledge, LineageInfo? lineage, bool includeDetailSections)
    {
        var text = $"# {knowledge.TableName}\n";
        text += $"**API:** {knowledge.DataSourceName} (ID: {knowledge.DataSourceId})\n";
        text += $"**Tag:** {knowledge.SchemaName}\n\n";

        if (!string.IsNullOrEmpty(knowledge.Description))
            text += $"## Description\n{knowledge.Description}\n\n";

        if (!string.IsNullOrEmpty(knowledge.BusinessPurpose))
            text += $"**Purpose:** {knowledge.BusinessPurpose}\n\n";

        if (knowledge.Columns.Count > 0)
        {
            text += "## Response Fields\n\n";
            text += "| Field | Type | Description |\n";
            text += "| --- | --- | --- |\n";
            foreach (var col in knowledge.Columns)
                text += $"| {col.Name} | {col.DataType} | {col.Description ?? ""} |\n";
            text += "\n";
        }

        text += FormatQualitySection(knowledge);
        if (includeDetailSections)
        {
            text += FormatCodeReferencesSection(knowledge);
            if (lineage != null)
            {
                text += FormatLineageSection(lineage);
            }
        }

        return text;
    }

    private static string FormatTableDocumentation(TableKnowledge knowledge, LineageInfo? lineage, bool includeDetailSections)
    {
        var text = $"# {knowledge.SchemaName}.{knowledge.TableName}\n";
        text += $"**Data Source:** {knowledge.DataSourceName} (ID: {knowledge.DataSourceId})\n\n";

        if (!string.IsNullOrEmpty(knowledge.Description))
            text += $"## Description\n{knowledge.Description}\n\n";

        if (!string.IsNullOrEmpty(knowledge.BusinessPurpose))
            text += $"**Business Purpose:** {knowledge.BusinessPurpose}\n\n";

        if (knowledge.Columns.Count > 0)
        {
            text += "## Columns\n\n";
            text += "| Column | Type | Nullable | PK | Description |\n";
            text += "| --- | --- | --- | --- | --- |\n";
            foreach (var col in knowledge.Columns)
            {
                var pk = col.IsPrimaryKey ? "Yes" : "";
                var nullable = col.IsNullable ? "Yes" : "No";
                var fk = col.ForeignKeyTable != null ? $" -> {col.ForeignKeyTable}.{col.ForeignKeyColumn}" : "";
                text += $"| {col.Name} | {col.DataType} | {nullable} | {pk} | {col.Description ?? ""}{fk} |\n";
            }
            text += "\n";
        }

        if (knowledge.Relationships.Count > 0)
        {
            text += "## Relationships\n\n";
            foreach (var rel in knowledge.Relationships)
                text += $"- {rel.Type}: {rel.RelatedSchema}.{rel.RelatedTable} ({rel.ForeignKeyColumn} -> {rel.ReferencedColumn})\n";
            text += "\n";
        }

        text += FormatQualitySection(knowledge);
        if (includeDetailSections)
        {
            text += FormatCodeReferencesSection(knowledge);
            if (lineage != null)
            {
                text += FormatLineageSection(lineage);
            }
        }

        return text;
    }

    private static string FormatQualitySection(TableKnowledge knowledge)
    {
        if (knowledge.QualityScore == null) return "";

        var text = $"## Data Quality\n\n**Score:** {knowledge.QualityScore:F1}%";
        if (knowledge.QualityTrend != null) text += $" (Trend: {knowledge.QualityTrend})";
        text += "\n\n";

        if (knowledge.QualityRules.Count > 0)
        {
            foreach (var rule in knowledge.QualityRules)
            {
                var status = rule.Passed ? "PASS" : "FAIL";
                var col = rule.ColumnName != null ? $" [{rule.ColumnName}]" : "";
                text += $"- {status}: {rule.RuleType}{col}";
                if (rule.Details != null) text += $" -- {rule.Details}";
                text += "\n";
            }
            text += "\n";
        }

        return text;
    }

    private static string FormatCodeReferencesSection(TableKnowledge knowledge)
    {
        if (knowledge.CodeReferences.Count == 0) return "";

        var text = "## Code References\n\n";
        foreach (var cr in knowledge.CodeReferences)
        {
            var location = cr.ClassName != null ? $"{cr.ClassName}.{cr.MethodName}" : cr.FilePath;
            text += $"- {cr.Type}: `{location}` ({cr.FilePath}:{cr.LineNumber})\n";
        }
        text += "\n";
        return text;
    }

    private static string FormatLineageSection(LineageInfo lineage)
    {
        if (lineage.WrittenBy.Count == 0 && lineage.ReadBy.Count == 0 && lineage.RelatedTables.Count == 0)
            return "";

        var text = "## Lineage\n\n";
        if (lineage.WrittenBy.Count > 0)
        {
            text += "**Written by:**\n";
            foreach (var node in lineage.WrittenBy)
                text += $"- {node.Type}: {node.Name}" + (node.Detail != null ? $" ({node.Detail})" : "") + "\n";
        }
        if (lineage.ReadBy.Count > 0)
        {
            text += "**Read by:**\n";
            foreach (var node in lineage.ReadBy)
                text += $"- {node.Type}: {node.Name}" + (node.Detail != null ? $" ({node.Detail})" : "") + "\n";
        }
        if (lineage.RelatedTables.Count > 0)
        {
            text += "**Related tables:**\n";
            foreach (var node in lineage.RelatedTables)
                text += $"- {node.Name}" + (node.Detail != null ? $" ({node.Detail})" : "") + "\n";
        }
        return text;
    }

    private async Task<string> GetDataSourceDocumentationAsync(int dataSourceId, int projectId, bool includeDetailSections, CancellationToken ct)
    {
        // Code references and documentation are counted, and the detailed context built, in the caller's project only.
        var knowledgeTask = knowledgeGraph.GetDataSourceKnowledgeAsync(dataSourceId, projectId, ct);

        // Concise omits the "Detailed Context" section entirely, so skip the lookup as well.
        var llmContextTask = includeDetailSections
            ? knowledgeGraph.GetContextForLlmAsync(dataSourceId, projectId, ct: ct)
            : null;

        var knowledge = await knowledgeTask;
        var llmContext = llmContextTask != null ? await llmContextTask : null;
        var isApi = knowledge.DataSourceType == DataSourceType.Api;

        var text = $"# {knowledge.Name}\n\n";

        if (knowledge.DatabaseEngine != null) text += $"**{(isApi ? "Type" : "Engine")}:** {knowledge.DatabaseEngine}\n";
        text += $"**{(isApi ? "Endpoints" : "Tables")}:** {knowledge.TableCount}\n";
        text += $"**Code References:** {knowledge.CodeReferenceCount}\n";
        text += $"**Documentation:** {(knowledge.HasDocumentation ? "Yes" : "Not yet generated")}\n";
        if (knowledge.OverallQualityScore != null)
            text += $"**Overall Quality Score:** {knowledge.OverallQualityScore:F1}%\n";
        text += "\n";

        if (knowledge.Schemas.Count > 0)
        {
            text += isApi ? "## Tags\n\n" : "## Schemas\n\n";
            foreach (var schema in knowledge.Schemas)
            {
                text += $"- **{schema.SchemaName}**: {schema.TableCount} {(isApi ? "endpoints" : "tables")}";
                if (schema.AvgQualityScore != null) text += $", avg quality: {schema.AvgQualityScore:F1}%";
                text += "\n";
            }
            text += "\n";
        }

        if (!string.IsNullOrEmpty(llmContext))
        {
            text += "## Detailed Context\n\n";
            text += llmContext + "\n";
        }

        return text;
    }

    // A knowledge source's document: the header outside the data block, the page body inside it. The body is neutralised
    // first and then cut, so the cut text is exactly what the block holds and the closing marker comes after any cut.
    private static string FormatKnowledgeSourceDocument(ImportedDocumentContent document, bool concise, int maxBytes)
    {
        var header = $"# {PromptData.OneLine(document.Title)}\n\n"
            + $"**Imported document:** {MarkdownCode.Span(PromptData.OneLine(document.Path))} (source: {PromptData.OneLine(document.SourceKey)}, imported {document.ImportedTime:yyyy-MM-dd HH:mm} UTC)\n"
            + SourceLine(document)
            + "\n";
        var fenceOverhead = PromptData.Fence(KnowledgeSourcePageLabel, "").Length;
        var body = PromptData.Neutralise(document.Content.TrimEnd('\n'));

        var conciseCut = concise
            ? CutAtLineBoundary(body, Math.Max(ConciseCharBudget - header.Length - fenceOverhead, 1))
            : null;
        body = conciseCut ?? body;
        var trailer = conciseCut == null ? "\n" : ConciseNotice;

        // Whatever the size limit leaves after the header, the block's markers and the trailer (counted at the most a
        // character can take) is the body's: the answer then fits, and the closing marker is never what gets cut.
        var bodyBytes = maxBytes - (MaxEscapedBytesPerChar * (header.Length + fenceOverhead + trailer.Length));
        if (bodyBytes < 0)
        {
            // Not even the header and an empty block fit: no block at all, so the outer size cut cannot leave one open.
            return header + PageTextDoesNotFitNotice;
        }

        body = ToolHelper.WithinByteBudget(body, bodyBytes);

        return header + PromptData.Fence(KnowledgeSourcePageLabel, body) + trailer;
    }

    // The text cut at the last line boundary within budget chars (a hard cut when there is none, never splitting a
    // surrogate pair), with an open ``` code fence closed; null when the text already fits.
    private static string? CutAtLineBoundary(string text, int budget)
    {
        if (text.Length <= budget)
        {
            return null;
        }

        var cut = text.LastIndexOf('\n', budget - 1);
        if (cut <= 0)
        {
            cut = budget;

            // Never split a surrogate pair on the hard cut: if the char AT the boundary is a low
            // surrogate, the kept text would end with its dangling high surrogate — back off one
            // char so the whole pair is dropped instead of emitting invalid UTF-16.
            if (char.IsLowSurrogate(text[cut]))
            {
                cut--;
            }
        }

        var kept = text[..cut].TrimEnd('\n');

        // A cut inside a fenced code block leaves the fence open, so the truncation notice (and
        // anything a renderer shows after it) would be swallowed into the code block. An odd number
        // of ``` markers in the kept text means an open fence — close it before the notice.
        if (CountFenceMarkers(kept) % 2 == 1)
        {
            kept += "\n```";
        }

        return kept;
    }

    private static int CountFenceMarkers(string text)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf("```", index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += 3;
        }

        return count;
    }

    // "**Source:** <link> (version N, last modified yyyy-MM-dd HH:mm UTC)" for a knowledge source's document whose link
    // is an https one; nothing otherwise.
    private static string SourceLine(ImportedDocumentContent document)
    {
        var link = ImportedDocumentSource.LinkOf(document.SourceUrl);
        if (link == null)
        {
            return "";
        }

        var details = new List<string>();
        if (!string.IsNullOrWhiteSpace(document.SourceVersion))
        {
            details.Add($"version {PromptData.OneLine(document.SourceVersion).Trim()}");
        }

        if (document.SourceModifiedTime != null)
        {
            details.Add($"last modified {document.SourceModifiedTime.Value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC");
        }

        var suffix = details.Count == 0 ? "" : $" ({string.Join(", ", details)})";

        return $"**Source:** {PromptData.OneLine(link)}{suffix}\n";
    }
}
