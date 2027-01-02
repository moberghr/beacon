using System.Reflection;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.DataMigration;
using Beacon.Core.Data.Entities.Projects;

namespace Beacon.Core.Services.Retention;

public enum RetentionKind
{
    /// <summary>Interaction content — nulled under the lock (empty string when the property is <c>required</c>).</summary>
    Content,

    /// <summary>Free-text error — replaced by its error class under the lock.</summary>
    ErrorClass,

    /// <summary>Structure, configuration or documentation — always kept.</summary>
    Structural
}

/// <param name="AlreadyRedacted">
/// CONVENTION (review F002): any brace that writes a non-null PLACEHOLDER for a Content property under the lock —
/// rather than nulling it — must register a matching predicate here in the same change, or the belt will destroy
/// what the brace wrote. The reflection test (SC2) checks classification completeness, not transform shape, so it
/// cannot catch this for you.
///
/// Optional predicate: when it returns true for the current value, the value IS the redacted form and the belt
/// leaves it alone. Needed where a brace rewrites a Content property into a structural shape rather than nulling
/// it (McpAuditLog.Parameters), so the belt cannot destroy what the brace just wrote.
/// </param>
public sealed record McpRetentionRule(Type Entity, string Property, RetentionKind Kind, Func<string, bool>? AlreadyRedacted = null);

/// <summary>
/// The single place every string property of every <c>Mcp*</c> entity, and of every content store outside MCP
/// (<see cref="ContentStores"/>: run history, notifications, the execution log, AI actor output, migration runs, uploaded files,
/// knowledge suggestions), is classified. The reflection test (<c>McpRetentionDenyListTests</c>) fails if a new column ships unclassified;
/// <c>ContentRetentionInterceptor</c> and the data retention job's content expiry are driven entirely by this table.
/// </summary>
public static class McpRetentionDenyList
{
    public static IReadOnlyList<McpRetentionRule> Rules { get; } =
    [
        // McpQuerySignal — the learning signal: everything the caller said or the model produced is content.
        Rule<McpQuerySignal>(nameof(McpQuerySignal.Tool), RetentionKind.Structural),
        Rule<McpQuerySignal>(nameof(McpQuerySignal.Question), RetentionKind.Content),
        Rule<McpQuerySignal>(nameof(McpQuerySignal.IntentClassification), RetentionKind.Structural),
        Rule<McpQuerySignal>(nameof(McpQuerySignal.RoutingDecision), RetentionKind.Content),
        Rule<McpQuerySignal>(nameof(McpQuerySignal.GeneratedSql), RetentionKind.Content),
        Rule<McpQuerySignal>(nameof(McpQuerySignal.TablesUsed), RetentionKind.Structural),
        Rule<McpQuerySignal>(nameof(McpQuerySignal.ColumnsUsed), RetentionKind.Structural),
        Rule<McpQuerySignal>(nameof(McpQuerySignal.SchemaValidationError), RetentionKind.ErrorClass),
        Rule<McpQuerySignal>(nameof(McpQuerySignal.ExecutionError), RetentionKind.ErrorClass),
        Rule<McpQuerySignal>(nameof(McpQuerySignal.DryRunError), RetentionKind.ErrorClass),
        Rule<McpQuerySignal>(nameof(McpQuerySignal.CorrectedSql), RetentionKind.Content),
        Rule<McpQuerySignal>(nameof(McpQuerySignal.UserCorrectedSql), RetentionKind.Content),
        Rule<McpQuerySignal>(nameof(McpQuerySignal.FeedbackNote), RetentionKind.Content),
        Rule<McpQuerySignal>(nameof(McpQuerySignal.CallerHash), RetentionKind.Structural),

        // The digest of the signal's SQL goes with the SQL it digests.
        Rule<McpQuerySignal>(nameof(McpQuerySignal.CandidateSqlHash), RetentionKind.Content),

        // McpAuditLog — the row itself is never skipped (§1.7); under the lock Parameters becomes the structural JSON.
        Rule<McpAuditLog>(nameof(McpAuditLog.Tool), RetentionKind.Structural),
        Rule<McpAuditLog>(nameof(McpAuditLog.Parameters), RetentionKind.Content, McpContentRedactor.IsStructuralAuditParameters),
        Rule<McpAuditLog>(nameof(McpAuditLog.ErrorMessage), RetentionKind.ErrorClass),
        Rule<McpAuditLog>(nameof(McpAuditLog.CallerKind), RetentionKind.Structural),
        Rule<McpAuditLog>(nameof(McpAuditLog.CallerHash), RetentionKind.Structural),
        Rule<McpAuditLog>(nameof(McpAuditLog.CorrelationId), RetentionKind.Structural),
        Rule<McpAuditLog>(nameof(McpAuditLog.TraceId), RetentionKind.Structural),
        Rule<McpAuditLog>(nameof(McpAuditLog.SpanId), RetentionKind.Structural),
        Rule<McpAuditLog>(nameof(McpAuditLog.McpSessionId), RetentionKind.Structural),
        Rule<McpAuditLog>(nameof(McpAuditLog.UpstreamRequestId), RetentionKind.Structural),

        // Who called, as configured (a system's name, never a user's) and as the client named itself: not what it asked.
        Rule<McpAuditLog>(nameof(McpAuditLog.CallerName), RetentionKind.Structural),
        Rule<McpAuditLog>(nameof(McpAuditLog.ClientName), RetentionKind.Structural),
        Rule<McpAuditLog>(nameof(McpAuditLog.ClientVersion), RetentionKind.Structural),

        // A keyed hash of the parameters: kept whatever the lock, so calls with the same input still match.
        Rule<McpAuditLog>(nameof(McpAuditLog.ContentHash), RetentionKind.Structural),
        Rule<McpAuditLog>(nameof(McpAuditLog.HmacKeyId), RetentionKind.Structural),
        Rule<McpAuditLog>(nameof(McpAuditLog.Hmac), RetentionKind.Structural),

        // McpAuditStatement — the statement text is content; its keyed hash, purpose, tables and error class are structure.
        Rule<McpAuditStatement>(nameof(McpAuditStatement.Purpose), RetentionKind.Structural),
        Rule<McpAuditStatement>(nameof(McpAuditStatement.SqlHash), RetentionKind.Structural),
        Rule<McpAuditStatement>(nameof(McpAuditStatement.Sql), RetentionKind.Content),
        Rule<McpAuditStatement>(nameof(McpAuditStatement.TablesJson), RetentionKind.Structural),
        Rule<McpAuditStatement>(nameof(McpAuditStatement.ErrorClass), RetentionKind.Structural),

        // McpLearnedPattern — PatternContent is Structural WITH A GUARD: under the lock it is only ever the
        // deterministic schema/table/column template (the LLM lesson extractor is disabled). The examples are
        // verbatim user content.
        Rule<McpLearnedPattern>(nameof(McpLearnedPattern.SchemaName), RetentionKind.Structural),
        Rule<McpLearnedPattern>(nameof(McpLearnedPattern.TableName), RetentionKind.Structural),
        Rule<McpLearnedPattern>(nameof(McpLearnedPattern.ColumnName), RetentionKind.Structural),
        Rule<McpLearnedPattern>(nameof(McpLearnedPattern.PatternContent), RetentionKind.Structural),
        Rule<McpLearnedPattern>(nameof(McpLearnedPattern.ExampleQuestion), RetentionKind.Content),
        Rule<McpLearnedPattern>(nameof(McpLearnedPattern.ExampleSql), RetentionKind.Content),

        // The digest of the pattern's content and examples goes with the examples it digests; a pattern whose digest was
        // cleared gets it again on its next decision or auto-approval.
        Rule<McpLearnedPattern>(nameof(McpLearnedPattern.ContentHash), RetentionKind.Content),

        // McpDocumentationPatch — schema documentation derived from PatternContent, not from interaction text.
        Rule<McpDocumentationPatch>(nameof(McpDocumentationPatch.TargetIdentifier), RetentionKind.Structural),
        Rule<McpDocumentationPatch>(nameof(McpDocumentationPatch.CurrentContent), RetentionKind.Structural),
        Rule<McpDocumentationPatch>(nameof(McpDocumentationPatch.ProposedContent), RetentionKind.Structural),
        Rule<McpDocumentationPatch>(nameof(McpDocumentationPatch.Reasoning), RetentionKind.Structural),
        Rule<McpDocumentationPatch>(nameof(McpDocumentationPatch.GeneratedByModel), RetentionKind.Structural),

        // McpDescriptionItem — who wrote a catalog description and when: names, a structure hash and a model name.
        Rule<McpDescriptionItem>(nameof(McpDescriptionItem.SchemaName), RetentionKind.Structural),
        Rule<McpDescriptionItem>(nameof(McpDescriptionItem.TableName), RetentionKind.Structural),
        Rule<McpDescriptionItem>(nameof(McpDescriptionItem.ColumnName), RetentionKind.Structural),
        Rule<McpDescriptionItem>(nameof(McpDescriptionItem.GeneratedByModel), RetentionKind.Structural),
        Rule<McpDescriptionItem>(nameof(McpDescriptionItem.StructureHash), RetentionKind.Structural),

        // McpEvalCase — a golden case copies the question and its SQL; promotion is blocked under the lock.
        Rule<McpEvalCase>(nameof(McpEvalCase.Question), RetentionKind.Content),
        Rule<McpEvalCase>(nameof(McpEvalCase.GoldSql), RetentionKind.Content),
        Rule<McpEvalCase>(nameof(McpEvalCase.GoldResultFingerprint), RetentionKind.Structural),
        Rule<McpEvalCase>(nameof(McpEvalCase.Notes), RetentionKind.Content),

        // McpEvalResult has no ProjectId: the belt can only apply the global decision; per-project redaction
        // happens in McpEvalService, which knows the run's project.
        Rule<McpEvalResult>(nameof(McpEvalResult.GeneratedSql), RetentionKind.Content),
        Rule<McpEvalResult>(nameof(McpEvalResult.ExecutionError), RetentionKind.ErrorClass),
        Rule<McpEvalResult>(nameof(McpEvalResult.JudgeVerdict), RetentionKind.Content),

        Rule<McpEvalRun>(nameof(McpEvalRun.Status), RetentionKind.Structural),
        Rule<McpEvalRun>(nameof(McpEvalRun.Notes), RetentionKind.Structural),

        // Admin-authored business glossary.
        Rule<McpGlossaryTerm>(nameof(McpGlossaryTerm.Term), RetentionKind.Structural),
        Rule<McpGlossaryTerm>(nameof(McpGlossaryTerm.Synonyms), RetentionKind.Structural),
        Rule<McpGlossaryTerm>(nameof(McpGlossaryTerm.Definition), RetentionKind.Structural),
        Rule<McpGlossaryTerm>(nameof(McpGlossaryTerm.TargetSchema), RetentionKind.Structural),
        Rule<McpGlossaryTerm>(nameof(McpGlossaryTerm.TargetTable), RetentionKind.Structural),
        Rule<McpGlossaryTerm>(nameof(McpGlossaryTerm.TargetColumn), RetentionKind.Structural),
        Rule<McpGlossaryTerm>(nameof(McpGlossaryTerm.MetricExpression), RetentionKind.Structural),

        // Project documentation, not interaction content.
        Rule<McpDocChunk>(nameof(McpDocChunk.ChunkText), RetentionKind.Structural),
        Rule<McpDocChunk>(nameof(McpDocChunk.ContextualBlurb), RetentionKind.Structural),

        Rule<McpEmbedding>(nameof(McpEmbedding.Model), RetentionKind.Structural),
        Rule<McpEmbedding>(nameof(McpEmbedding.ModelFingerprint), RetentionKind.Structural),
        Rule<McpEmbedding>(nameof(McpEmbedding.ContentHash), RetentionKind.Structural),

        // Admin configuration: prompts, tool descriptions, PII patterns.
        Rule<McpSettings>(nameof(McpSettings.AskSystemPrompt), RetentionKind.Structural),
        Rule<McpSettings>(nameof(McpSettings.GlobalInstruction), RetentionKind.Structural),
        Rule<McpSettings>(nameof(McpSettings.GetContextDescription), RetentionKind.Structural),
        Rule<McpSettings>(nameof(McpSettings.SearchDescription), RetentionKind.Structural),
        Rule<McpSettings>(nameof(McpSettings.QueryDescription), RetentionKind.Structural),
        Rule<McpSettings>(nameof(McpSettings.GetDocumentationDescription), RetentionKind.Structural),
        Rule<McpSettings>(nameof(McpSettings.AskDescription), RetentionKind.Structural),
        Rule<McpSettings>(nameof(McpSettings.CustomPiiPatterns), RetentionKind.Structural),

        Rule<McpProjectSettings>(nameof(McpProjectSettings.GlobalInstruction), RetentionKind.Structural),
        Rule<McpProjectSettings>(nameof(McpProjectSettings.CustomPiiPatterns), RetentionKind.Structural),

        // Subscription runs: the SQL that ran and the stored result snapshot are content. The comment is structure: it
        // only ever holds generic reasons and recipient ids, never remote or database text.
        Rule<QueryExecutionHistory>(nameof(QueryExecutionHistory.CompiledSql), RetentionKind.Content),
        Rule<QueryExecutionHistory>(nameof(QueryExecutionHistory.Results), RetentionKind.Content),
        Rule<QueryExecutionHistory>(nameof(QueryExecutionHistory.Comment), RetentionKind.Structural),

        Rule<Notification>(nameof(Notification.Results), RetentionKind.Content),

        // The execution log of previews and ad-hoc runs: the statement text is content, its error text becomes its class.
        Rule<ManualQueryExecutionLog>(nameof(ManualQueryExecutionLog.UserId), RetentionKind.Structural),
        Rule<ManualQueryExecutionLog>(nameof(ManualQueryExecutionLog.QueryText), RetentionKind.Content),
        Rule<ManualQueryExecutionLog>(nameof(ManualQueryExecutionLog.ExecutionContext), RetentionKind.Structural),
        Rule<ManualQueryExecutionLog>(nameof(ManualQueryExecutionLog.ErrorMessage), RetentionKind.ErrorClass),
        Rule<ManualQueryExecutionLog>(nameof(ManualQueryExecutionLog.HmacKeyId), RetentionKind.Structural),
        Rule<ManualQueryExecutionLog>(nameof(ManualQueryExecutionLog.Hmac), RetentionKind.Structural),

        // AI actors: everything the model wrote about the data is content; the model name is structure.
        Rule<AiActorExecution>(nameof(AiActorExecution.Model), RetentionKind.Structural),
        Rule<AiActorExecution>(nameof(AiActorExecution.DecisionSummary), RetentionKind.Content),
        Rule<AiActorExecution>(nameof(AiActorExecution.ActionsJson), RetentionKind.Content),
        Rule<AiActorExecution>(nameof(AiActorExecution.ErrorMessage), RetentionKind.ErrorClass),
        Rule<AiActorExecution>(nameof(AiActorExecution.DetailedAnalysis), RetentionKind.Content),
        Rule<AiActorExecution>(nameof(AiActorExecution.FindingsJson), RetentionKind.Content),

        Rule<AiActorConversation>(nameof(AiActorConversation.MessageContent), RetentionKind.Content),
        Rule<AiActorConversation>(nameof(AiActorConversation.Model), RetentionKind.Structural),
        Rule<AiActorConversation>(nameof(AiActorConversation.Metadata), RetentionKind.Content),

        // Data migration runs: the statement that read the source and its parameters are content.
        Rule<MigrationExecutionHistory>(nameof(MigrationExecutionHistory.ErrorMessage), RetentionKind.ErrorClass),
        Rule<MigrationExecutionHistory>(nameof(MigrationExecutionHistory.ExecutedQuery), RetentionKind.Content),
        Rule<MigrationExecutionHistory>(nameof(MigrationExecutionHistory.QueryParameters), RetentionKind.Content),

        // An uploaded file waiting to be read: the write-time lock leaves the encrypted form alone, or no file could ever be
        // uploaded under it (the document it becomes is documentation, kept like every imported one). The content expiry
        // clears it, and its task then finds no file.
        Rule<ProjectDocumentUpload>(
            nameof(ProjectDocumentUpload.Payload),
            RetentionKind.Content,
            x => x.StartsWith(ProjectDocumentUpload.EncryptedPrefix, StringComparison.Ordinal)),

        // ProjectKnowledgeSuggestion — what someone asked or proposed, waiting for a curator: untrusted, and it may hold
        // personal data. A row whose question is cleared is no longer listed.
        Rule<ProjectKnowledgeSuggestion>(nameof(ProjectKnowledgeSuggestion.Question), RetentionKind.Content),
        Rule<ProjectKnowledgeSuggestion>(nameof(ProjectKnowledgeSuggestion.Answer), RetentionKind.Content),
        Rule<ProjectKnowledgeSuggestion>(nameof(ProjectKnowledgeSuggestion.Link), RetentionKind.Content)
    ];

    /// <summary>
    /// The content stores outside MCP. They carry no project (but for <see cref="ProjectKnowledgeSuggestion"/>, whose
    /// project's own lock applies), so the content lock applies to them through the global decision (<c>RetainQueryContent</c> off globally, or <c>Beacon:Mcp:ForceNoContentRetention</c>), and the data
    /// retention job clears their content after <c>Beacon:Retention:ContentDays</c>.
    /// </summary>
    public static IReadOnlyList<Type> ContentStores { get; } =
    [
        typeof(QueryExecutionHistory),
        typeof(Notification),
        typeof(ManualQueryExecutionLog),
        typeof(AiActorExecution),
        typeof(AiActorConversation),
        typeof(MigrationExecutionHistory),
        typeof(ProjectDocumentUpload),
        typeof(ProjectKnowledgeSuggestion)
    ];

    /// <summary>Content properties declared <c>required</c>: they get <c>""</c> instead of <c>null</c>.</summary>
    public static IReadOnlySet<string> RequiredStringProperties { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        Key(typeof(McpQuerySignal), nameof(McpQuerySignal.Question)),
        Key(typeof(McpEvalCase), nameof(McpEvalCase.Question)),
        Key(typeof(McpEvalCase), nameof(McpEvalCase.GoldSql)),
        Key(typeof(QueryExecutionHistory), nameof(QueryExecutionHistory.CompiledSql)),
        Key(typeof(ManualQueryExecutionLog), nameof(ManualQueryExecutionLog.QueryText)),
        Key(typeof(AiActorConversation), nameof(AiActorConversation.MessageContent)),
        Key(typeof(MigrationExecutionHistory), nameof(MigrationExecutionHistory.ExecutedQuery)),
        Key(typeof(ProjectDocumentUpload), nameof(ProjectDocumentUpload.Payload)),
        Key(typeof(ProjectKnowledgeSuggestion), nameof(ProjectKnowledgeSuggestion.Question))
    };

    private static readonly Dictionary<Type, Func<object, int?>> ProjectIdSelectors = new()
    {
        [typeof(McpQuerySignal)] = x => ((McpQuerySignal)x).ProjectId,
        [typeof(McpAuditLog)] = x => ((McpAuditLog)x).ProjectId,
        [typeof(McpAuditStatement)] = x => ((McpAuditStatement)x).ProjectId,
        [typeof(McpLearnedPattern)] = x => ((McpLearnedPattern)x).ProjectId,
        [typeof(McpDocumentationPatch)] = x => ((McpDocumentationPatch)x).ProjectId,
        [typeof(McpEvalCase)] = x => ((McpEvalCase)x).ProjectId,
        [typeof(McpEvalRun)] = x => ((McpEvalRun)x).ProjectId,
        [typeof(McpGlossaryTerm)] = x => ((McpGlossaryTerm)x).ProjectId,
        [typeof(McpDocChunk)] = x => ((McpDocChunk)x).ProjectId,
        [typeof(McpEmbedding)] = x => ((McpEmbedding)x).ProjectId,
        [typeof(McpProjectSettings)] = x => ((McpProjectSettings)x).ProjectId,
        [typeof(ProjectKnowledgeSuggestion)] = x => ((ProjectKnowledgeSuggestion)x).ProjectId
    };

    private static readonly Dictionary<Type, McpRetentionRule[]> RulesByEntity = Rules
        .GroupBy(x => x.Entity)
        .ToDictionary(x => x.Key, x => x.ToArray());

    /// <summary>The rules for an entity type, or an empty list when the type is not registered.</summary>
    public static IReadOnlyList<McpRetentionRule> RulesFor(Type entity) =>
        RulesByEntity.TryGetValue(entity, out var rules) ? rules : [];

    /// <summary>The project-id accessor for an entity type, or <c>null</c> when the entity carries no project.</summary>
    public static Func<object, int?>? ProjectIdSelector(Type entity) =>
        ProjectIdSelectors.TryGetValue(entity, out var selector) ? selector : null;

    /// <summary>True when the property must be set to <c>""</c> rather than <c>null</c>.</summary>
    public static bool IsRequiredString(Type entity, string property) =>
        RequiredStringProperties.Contains(Key(entity, property));

    /// <summary>Every writable public string property of an entity — the set the registry must partition.</summary>
    public static IReadOnlyList<PropertyInfo> StringProperties(Type entity) =>
        entity.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(x => x.PropertyType == typeof(string))
            .Where(x => x.CanRead)
            .Where(x => x.CanWrite)
            .OrderBy(x => x.Name, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// The <c>Entity.Property</c> keys the registry does not classify. Empty is the only acceptable result for the
    /// real entity set (SC2); the test also feeds a synthetic type through it to prove the check bites.
    /// </summary>
    public static IReadOnlyList<string> UnclassifiedProperties(IEnumerable<Type> entities)
    {
        var classified = new HashSet<string>(Rules.Select(x => Key(x.Entity, x.Property)), StringComparer.Ordinal);
        var unclassified = new List<string>();

        foreach (var entity in entities)
        {
            foreach (var property in StringProperties(entity))
            {
                if (!classified.Contains(Key(entity, property.Name)))
                {
                    unclassified.Add(Key(entity, property.Name));
                }
            }
        }

        return unclassified;
    }

    private static McpRetentionRule Rule<TEntity>(string property, RetentionKind kind, Func<string, bool>? alreadyRedacted = null) =>
        new(typeof(TEntity), property, kind, alreadyRedacted);

    private static string Key(Type entity, string property) => $"{entity.Name}.{property}";
}
