using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Beacon.AI.Services;
using Beacon.AI.Services.Knowledge;
using Beacon.AI.Services.LlmProviders;
using Beacon.Core.Authorization;
using Beacon.Core.Data;
using Beacon.Core.Data.Enums;
using Beacon.Core.Exceptions;
using Beacon.Core.HostDocs;
using Beacon.Core.Models.Ai;
using Beacon.Core.SecurityAudit;
using FluentAssertions;
using NUnit.Framework;

namespace Beacon.Tests.Unit.Hosting;

/// <summary>
/// The types a host may call in-process, pinned with the members the docs page "Use Beacon's services from your host"
/// (<c>docs/site/src/content/docs/integrate/host-services.md</c>) lists: each must be visible outside Beacon with exactly
/// this signature. This project sees Beacon's internals, so a call that compiles here proves nothing; the test reads the
/// visibility instead. A member may be added freely. One that is removed, made internal or changed breaks hosts: change
/// the manifest and the page together, on purpose. Nullable reference annotations are not part of the signature.
/// </summary>
[TestFixture]
public class HostServiceSurfaceTests
{
    private const BindingFlags DeclaredPublic = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    // The services the page's first table lists.
    private static readonly IReadOnlyDictionary<Type, string[]> Services = new Dictionary<Type, string[]>
    {
        [typeof(ILlmProvider)] =
        [
            "Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)",
            "Task<TokenCount> CountTokensAsync(string text, CancellationToken cancellationToken = default)"
        ],
        [typeof(LlmRequestQueue)] =
        [
            "Task<LlmResponse> EnqueueRequestAsync(ILlmProvider provider, LlmRequest request, CancellationToken cancellationToken = default)"
        ],
        [typeof(IKnowledgeGraphService)] =
        [
            "Task<TableKnowledge> GetTableKnowledgeAsync(int dataSourceId, int projectId, string schemaName, string tableName, CancellationToken ct = default)",
            "Task<DataSourceKnowledge> GetDataSourceKnowledgeAsync(int dataSourceId, int projectId, CancellationToken ct = default)",
            "Task<List<SearchResult>> SearchAsync(string query, int projectId, int? dataSourceId = null, int maxResults = 20, CancellationToken ct = default)",
            "Task<List<SearchResult>> SearchProjectAsync(string query, int projectId, int maxResults = 20, CancellationToken ct = default)",
            "Task<LineageInfo> GetLineageAsync(int dataSourceId, int projectId, string schemaName, string tableName, CancellationToken ct = default)",
            "Task<string> GetContextForLlmAsync(int dataSourceId, int projectId, string schemaName = null, string tableName = null, CancellationToken ct = default)",
            "Task<string> GetProjectContextForLlmAsync(int projectId, CancellationToken ct = default)",
            "Task<List<DataSourceKnowledge>> GetProjectDataSourcesAsync(int projectId, CancellationToken ct = default)",
            "Task<SmartSchemaContext> GetSmartContextForAskAsync(int dataSourceId, int projectId, string question, bool liveValueProbes, CancellationToken ct = default)",
            "Task<Dictionary<string, HashSet<string>>> GetSchemaCatalogAsync(int dataSourceId, int projectId, CancellationToken ct = default)",
            "Task<string> GetTablesContextAsync(int dataSourceId, int projectId, IEnumerable<string> tableNames, CancellationToken ct = default)",
            "Task<List<LearnedPatternInfo>> GetRelevantPatternsAsync(int dataSourceId, int projectId, List<string> tableNames, string question = null, int maxPatterns = 10, int budgetChars = 1500, CancellationToken ct = default)",
            "Task<IReadOnlyList<DocChunkHit>> GetRelevantDocChunksAsync(int projectId, string question, int topK, CancellationToken ct = default)"
        ],
        [typeof(IImportedDocumentWriter)] =
        [
            "Task<ImportedDocumentWriteResult> WriteAsync(int projectId, IReadOnlyList<ImportedDocumentSet> sets, CancellationToken cancellationToken)"
        ],
        [typeof(PromptData)] =
        [
            "const string Rule",
            "static string Fence(string label, string content)",
            "static string OneLine(string text)",
            "static string Neutralise(string text)"
        ],
        [typeof(ISecurityAuditRecorder)] =
        [
            "Task StageAsync(BeaconContext context, SecurityAuditEntry entry, CancellationToken cancellationToken)",
            "Task SaveWithEventsAsync(BeaconContext context, Func<IEnumerable<SecurityAuditEntry>> events, CancellationToken cancellationToken)",
            "Task<T> SaveWithEventsAsync<T>(BeaconContext context, Func<Task<T>> change, Func<T, IEnumerable<SecurityAuditEntry>> events, CancellationToken cancellationToken)",
            "Task RecordAsync(SecurityAuditEntry entry, CancellationToken cancellationToken)",
            "Task RecordRequiredAsync(SecurityAuditEntry entry, CancellationToken cancellationToken)",
            "Task RecordExemptAsync(SecurityAuditEntry entry, CancellationToken cancellationToken)",
            "string CallerHashOf(string tenantOrIssuer, string subject)"
        ],
        [typeof(IRunAsScope)] =
        [
            "bool IsSet { get; }",
            "string OwnerUserId { get; }",
            "void RunAs(string ownerUserId)"
        ],
        [typeof(ISystemWorkScope)] =
        [
            "bool IsSystemWork { get; }",
            "void MarkAsSystemWork()"
        ],
        [typeof(IProjectAccessEvaluator)] =
        [
            "Task<ProjectAccessScope> GetScopeAsync(CancellationToken cancellationToken)"
        ]
    };

    // What a call to a service passes or reads. An empty list pins the type alone.
    private static readonly IReadOnlyDictionary<Type, string[]> SupportingTypes = new Dictionary<Type, string[]>
    {
        [typeof(LlmRequest)] =
        [
            "new()",
            "List<ChatMessage> Messages { get; init; }",
            "string SystemPrompt { get; init; }",
            "decimal Temperature { get; init; }",
            "int MaxTokens { get; init; }",
            "LlmRequestPriority Priority { get; init; }"
        ],
        [typeof(LlmRequestPriority)] = ["Interactive = 0", "Background = 1"],
        [typeof(ChatMessage)] = ["new(ConversationRole Role, string Content)"],
        [typeof(ConversationRole)] = [],
        [typeof(LlmResponse)] =
        [
            "string Content { get; init; }",
            "int InputTokens { get; init; }",
            "int OutputTokens { get; init; }",
            "string Model { get; init; }",
            "decimal Cost { get; init; }",
            "bool Truncated { get; init; }"
        ],
        [typeof(TokenCount)] = ["int Tokens { get; init; }"],
        [typeof(AiServiceException)] = [],
        [typeof(LlmQueueSaturatedException)] = [],
        [typeof(LlmTransientException)] = [],
        [typeof(TableKnowledge)] = [],
        [typeof(DataSourceKnowledge)] = [],
        [typeof(SearchResult)] = [],
        [typeof(LineageInfo)] = [],
        [typeof(SmartSchemaContext)] = [],
        [typeof(LearnedPatternInfo)] = [],
        [typeof(DocChunkHit)] =
        [
            "string ChunkText { get; init; }",
            "string ContextualBlurb { get; init; }",
            "int ChunkId { get; init; }",
            "ProjectDocSectionType? SectionType { get; init; }",
            "bool FromSection { get; init; }"
        ],
        [typeof(ImportedDocumentInput)] = ["new(string Path, string Title, string Content, string FrontmatterJson)"],
        [typeof(ImportedDocumentSet)] =
        [
            "new(string SourceKey, IReadOnlyList<ImportedDocumentInput> Documents, ImportedDocumentRemoval Removal)",
            "IReadOnlyCollection<string> RemovePaths { get; init; }"
        ],
        [typeof(ImportedDocumentRemoval)] = ["CompleteSet = 1", "PartialSet = 2"],
        [typeof(ImportedDocumentWriteResult)] =
        [
            "int Added { get; init; }",
            "int Updated { get; init; }",
            "int Unchanged { get; init; }",
            "int Removed { get; init; }",
            "int ChunksWritten { get; init; }",
            "bool ReindexFailed { get; init; }"
        ],
        [typeof(SecurityAuditEntry)] =
        [
            "new(string action)",
            "SecurityAuditEntry On(string resourceType, int? resourceId)",
            "SecurityAuditEntry InProject(int? projectId)",
            "SecurityAuditEntry With(SecurityAuditDetails details)",
            "SecurityAuditEntry By(SecurityAuditActor actor)"
        ],
        [typeof(SecurityAuditDetails)] = ["new()"],
        [typeof(SecurityAuditActor)] = [],
        [typeof(SecurityAuditActions)] = ["const string SignedOut"],
        [typeof(SecurityAuditResources)] = ["const string User"],
        [typeof(SecurityAuditUnavailableException)] = [],
        [typeof(BeaconContext)] = [],
        [typeof(ProjectAccessScope)] = ["bool Allows(int projectId, ProjectAction action)"],
        [typeof(ProjectAction)] = ["Read = 1", "Query = 3", "Curate = 7"]
    };

    private static IEnumerable<TestCaseData> PinnedTypes() =>
        Services
            .Concat(SupportingTypes)
            .Select(x => new TestCaseData(x.Key, x.Value).SetArgDisplayNames(x.Key.Name));

    [TestCaseSource(nameof(PinnedTypes))]
    public void PinnedType_IsPublic_WithItsListedMembers(Type type, string[] members)
    {
        type.IsVisible.Should().BeTrue($"a host calls {type.FullName} from its own assembly");

        var missing = members
            .Except(SignaturesOf(type))
            .ToList();
        missing.Should().BeEmpty($"hosts use these members of {type.FullName} (docs: integrate/host-services)");
    }

    [Test]
    public void DocsPage_NamesEveryPinnedServiceAndMember()
    {
        var page = File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "site", "src", "content", "docs", "integrate", "host-services.md"));
        var names = Services
            .SelectMany(x => x.Value.Select(MemberNameOf).Prepend(x.Key.Name))
            .Distinct()
            .ToList();

        var missing = names
            .Where(x => !Regex.IsMatch(page, $@"\b{Regex.Escape(x)}\b", RegexOptions.None, TimeSpan.FromSeconds(5)))
            .ToList();

        missing.Should().BeEmpty("the page and this manifest list the same surface");
    }

    [Test]
    public void Signatures_LeaveOutWhatAHostCannotSee()
    {
        var signatures = SignaturesOf(typeof(PartlyVisible));

        signatures.Should().BeEquivalentTo("new()", "int Shown { get; }", "void Call(int? id = null)");
    }

    // The member's name: the last word before its parameters, its accessors or its generic parameters.
    private static string MemberNameOf(string signature)
    {
        var declaration = signature
            .Split('(', '{')[0]
            .TrimEnd();

        return declaration
            .Split(' ')[^1]
            .Split('<')[0];
    }

    private static List<string> SignaturesOf(Type type)
    {
        if (type.IsEnum)
        {
            return Enum.GetNames(type)
                .Select(x => $"{x} = {Convert.ToInt64(Enum.Parse(type, x), CultureInfo.InvariantCulture)}")
                .ToList();
        }

        var constructors = type.GetConstructors()
            .Select(x => $"new({ParametersOf(x)})");
        var fields = type.GetFields(DeclaredPublic)
            .Select(x => $"{(x.IsLiteral ? "const " : "")}{NameOf(x.FieldType)} {x.Name}");
        var properties = type.GetProperties(DeclaredPublic)
            .Select(PropertyOf);
        var methods = type.GetMethods(DeclaredPublic)
            .Where(x => !x.IsSpecialName)
            .Select(MethodOf);

        return constructors
            .Concat(fields)
            .Concat(properties)
            .Concat(methods)
            .ToList();
    }

    private static string PropertyOf(PropertyInfo property)
    {
        var setter = property.GetSetMethod();
        var isInit = setter?.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit)) == true;
        var get = property.GetGetMethod() == null ? "" : "get; ";
        var set = setter == null ? "" : isInit ? "init; " : "set; ";

        return $"{NameOf(property.PropertyType)} {property.Name} {{ {get}{set}}}";
    }

    private static string MethodOf(MethodInfo method)
    {
        var generic = method.IsGenericMethodDefinition
            ? $"<{string.Join(", ", method.GetGenericArguments().Select(NameOf))}>"
            : "";

        return $"{(method.IsStatic ? "static " : "")}{NameOf(method.ReturnType)} {method.Name}{generic}({ParametersOf(method)})";
    }

    private static string ParametersOf(MethodBase method)
    {
        return string.Join(", ", method.GetParameters().Select(x => $"{NameOf(x.ParameterType)} {x.Name}{DefaultOf(x)}"));
    }

    private static string DefaultOf(ParameterInfo parameter)
    {
        if (!parameter.HasDefaultValue)
        {
            return "";
        }

        if (parameter.DefaultValue != null)
        {
            return $" = {Convert.ToString(parameter.DefaultValue, CultureInfo.InvariantCulture)}";
        }

        var isNullable = !parameter.ParameterType.IsValueType || Nullable.GetUnderlyingType(parameter.ParameterType) != null;

        return isNullable ? " = null" : " = default";
    }

    private static string NameOf(Type type)
    {
        if (Nullable.GetUnderlyingType(type) is { } underlying)
        {
            return NameOf(underlying) + "?";
        }

        if (type.IsGenericType)
        {
            return $"{type.Name.Split('`')[0]}<{string.Join(", ", type.GetGenericArguments().Select(NameOf))}>";
        }

        return type switch
        {
            _ when type == typeof(void) => "void",
            _ when type == typeof(string) => "string",
            _ when type == typeof(int) => "int",
            _ when type == typeof(bool) => "bool",
            _ when type == typeof(decimal) => "decimal",
            _ => type.Name
        };
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Beacon.slnx")))
        {
            directory = directory.Parent;
        }

        directory.Should().NotBeNull("the tests run inside the repository");

        return directory!.FullName;
    }

    private sealed class PartlyVisible
    {
        public int Shown { get; internal set; }

        internal int Hidden { get; set; }

        public void Call(int? id = null)
        {
            Hidden = id ?? 0;
        }

        internal void HiddenCall()
        {
            Hidden = 0;
        }
    }
}
