using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Beacon.Core.Data.Enums;

namespace Beacon.Core.Configuration;

/// <summary>
/// Whether this deployment imports pages from external documentation sites (Confluence Cloud) into projects, which sites
/// those knowledge sources and <see cref="Website"/> sources may reach, and how many pages one sync may import, bound from <c>Beacon:KnowledgeSources</c>.
/// The switch is a deployment lock no Admin setting lifts: while it is off the knowledge-source routes are not mapped, no
/// source is created, changed, tested or synced whoever asks (an Admin included, and any in-process caller), the nightly
/// job syncs none, and the host policy refuses every site. Each other type (<see cref="Website"/>, <see cref="Push"/>, …)
/// has a lock of its own: none turns another on.
/// </summary>
public sealed class KnowledgeSourceOptions
{
    public const string SectionName = "Beacon:KnowledgeSources";

    // How many times its longest permitted text one document's chunks may hold together.
    internal const long MaxChunkOverlapFactor = 16;

    /// <summary>The default of <see cref="MaxPagesPerSync"/>.</summary>
    public const int DefaultMaxPagesPerSync = 5_000;

    /// <summary>The largest <see cref="MaxPagesPerSync"/> accepted.</summary>
    public const int MaxAllowedPagesPerSync = 100_000;

    /// <summary>Maps the knowledge-source routes and allows sources to connect and sync. Default false.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// The site hosts a knowledge source may reach: exact host names, or <c>*.example.com</c> for any host below
    /// <c>example.com</c> (not <c>example.com</c> itself, and at least two labels after <c>*.</c>); case-insensitive, ASCII
    /// only (an internationalised name in its <c>xn--</c> form), never an IP address. Empty (the default) leaves hosts
    /// unrestricted, which the regulated profile refuses while <see cref="Enabled"/> or <see cref="Website"/> is on. The names are matched as the
    /// site URL writes them; the addresses they resolve to are judged when the client connects, by the outbound address
    /// rules of <c>Beacon:DataSources:Outbound</c>.
    /// </summary>
    public List<string> AllowedHosts { get; set; } = [];

    /// <summary>The most pages one sync of a knowledge source imports, and one of a website requests. Default 5,000; between 1 and <see cref="MaxAllowedPagesPerSync"/>.</summary>
    public int MaxPagesPerSync { get; set; } = DefaultMaxPagesPerSync;

    /// <summary>Documents external systems push into a project (<c>Beacon:KnowledgeSources:Push</c>).</summary>
    public KnowledgeSourcePushOptions Push { get; set; } = new();

    /// <summary>Question-and-answer pairs curators write for a project (<c>Beacon:KnowledgeSources:QuestionAnswers</c>).</summary>
    public KnowledgeSourceQuestionAnswerOptions QuestionAnswers { get; set; } = new();

    /// <summary>Files a DataSourceAdmin uploads as project documents (<c>Beacon:KnowledgeSources:Upload</c>).</summary>
    public KnowledgeSourceUploadOptions Upload { get; set; } = new();

    /// <summary>Gaps and question-and-answer pairs people and applications suggest to a project's curators (<c>Beacon:KnowledgeSources:Suggestions</c>).</summary>
    public KnowledgeSourceSuggestionOptions Suggestions { get; set; } = new();

    /// <summary>Public websites whose pages are imported (<c>Beacon:KnowledgeSources:Website</c>).</summary>
    public KnowledgeSourceWebsiteOptions Website { get; set; } = new();

    /// <summary>Whether any type of knowledge source is on, so the routes they share are mapped.</summary>
    internal bool AnyEnabled => Enabled || Push.Enabled || QuestionAnswers.Enabled || Upload.Enabled || Website.Enabled;

    /// <summary>Whether a type that reads an external site is on.</summary>
    internal bool ReachesSites => Enabled || Website.Enabled;

    /// <summary>Whether the deployment lock of <paramref name="type"/> is on; an unknown type never is.</summary>
    internal bool IsEnabled(KnowledgeSourceType type)
    {
        return type switch
        {
            KnowledgeSourceType.Confluence => Enabled,
            KnowledgeSourceType.Push => Push.Enabled,
            KnowledgeSourceType.QuestionAnswers => QuestionAnswers.Enabled,
            KnowledgeSourceType.Upload => Upload.Enabled,
            KnowledgeSourceType.Website => Website.Enabled,
            _ => false
        };
    }

    /// <summary>Whether these options meet the regulated profile: no type that reads a site is on, or a host list is set.</summary>
    internal bool MeetsRegulatedProfile => !ReachesSites || AllowedHosts.Count > 0;

    /// <summary>The options as <paramref name="configuration"/> sets them, for a judge that has no bound options.</summary>
    internal static KnowledgeSourceOptions From(IConfiguration configuration)
    {
        return configuration.GetSection(SectionName).Get<KnowledgeSourceOptions>() ?? new KnowledgeSourceOptions();
    }
}

/// <summary>
/// The push API: external systems write documents into a project with an API key its push source names. The switch is a
/// deployment lock no Admin setting lifts: while it is off the push routes are not mapped, and no push source is created,
/// changed or written to, whoever asks. The limits bound what one source may store; a write that lowers a source's
/// size is accepted also above a limit that was lowered later.
/// </summary>
public sealed class KnowledgeSourcePushOptions
{
    public const int DefaultMaxDocumentBytes = 512 * 1024;

    /// <summary>
    /// The largest <see cref="MaxDocumentBytes"/> accepted: a request body on Beacon's API is at most 2 MiB by default, and
    /// JSON escaping makes a document larger.
    /// </summary>
    public const int MaxAllowedDocumentBytes = 1024 * 1024;

    public const int DefaultMaxDocumentsPerSource = 2_000;

    public const int MaxAllowedDocumentsPerSource = 100_000;

    public const int DefaultMaxChunksPerDocument = 2_000;

    public const int MaxAllowedChunksPerDocument = 50_000;

    public const long DefaultMaxSourceBytes = 50L * 1024 * 1024;

    public const long MaxAllowedSourceBytes = 1024L * 1024 * 1024;

    /// <summary>Maps the push routes and allows push sources. Default false.</summary>
    public bool Enabled { get; set; }

    /// <summary>The largest document, in UTF-8 bytes of its content. Default 512 KiB; between 1 and <see cref="MaxAllowedDocumentBytes"/>.</summary>
    public int MaxDocumentBytes { get; set; } = DefaultMaxDocumentBytes;

    /// <summary>
    /// The most search chunks one document may make: groups of its sentences, each embedded on its own while the push waits.
    /// Default 2,000; between 1 and <see cref="MaxAllowedChunksPerDocument"/>.
    /// </summary>
    public int MaxChunksPerDocument { get; set; } = DefaultMaxChunksPerDocument;

    /// <summary>
    /// The most characters one document's chunks hold together: 16 times <see cref="MaxDocumentBytes"/>. The default chunk
    /// settings (5 sentences, 1 shared) need about 1.25 times the document; only an overlap close to the window passes it.
    /// </summary>
    internal long MaxChunkCharactersPerDocument => KnowledgeSourceOptions.MaxChunkOverlapFactor * MaxDocumentBytes;

    /// <summary>The most live documents one push source holds. Default 2,000; between 1 and <see cref="MaxAllowedDocumentsPerSource"/>.</summary>
    public int MaxDocumentsPerSource { get; set; } = DefaultMaxDocumentsPerSource;

    /// <summary>The most content one push source's live documents hold together, in UTF-8 bytes. Default 50 MiB; between 1 and <see cref="MaxAllowedSourceBytes"/>.</summary>
    public long MaxSourceBytes { get; set; } = DefaultMaxSourceBytes;
}

/// <summary>
/// Question-and-answer pairs: a project's curators write them in the app. The switch is a deployment lock no Admin setting
/// lifts: while it is off their routes are not mapped, and no pair is added, changed or deleted, whoever asks.
/// </summary>
public sealed class KnowledgeSourceQuestionAnswerOptions
{
    public const int DefaultMaxAnswerLength = 8_000;

    public const int MaxAllowedAnswerLength = 100_000;

    public const int DefaultMaxPairsPerProject = 1_000;

    public const int MaxAllowedPairsPerProject = 10_000;

    /// <summary>Maps the routes and allows pairs. Default false.</summary>
    public bool Enabled { get; set; }

    /// <summary>The longest answer, in characters. Default 8,000; between 1 and <see cref="MaxAllowedAnswerLength"/>.</summary>
    public int MaxAnswerLength { get; set; } = DefaultMaxAnswerLength;

    /// <summary>The most live pairs one project holds. Default 1,000; between 1 and <see cref="MaxAllowedPairsPerProject"/>.</summary>
    public int MaxPairsPerProject { get; set; } = DefaultMaxPairsPerProject;
}

/// <summary>
/// Knowledge gaps and suggested question-and-answer pairs that wait for a project's curators. The switch is a deployment
/// lock no Admin setting lifts: while it is off the routes are not mapped, and nothing is submitted, listed or decided,
/// whoever asks. It needs <see cref="KnowledgeSourceOptions.QuestionAnswers"/>, which an accepted one becomes a pair of.
/// </summary>
public sealed class KnowledgeSourceSuggestionOptions
{
    public const int DefaultMaxWaitingPerProject = 500;

    /// <summary>The largest <see cref="MaxWaitingPerProject"/> accepted: each report is compared with every gap that waits.</summary>
    public const int MaxAllowedWaitingPerProject = 2_000;

    public const int DefaultMaxPerMinute = 30;

    public const int MaxAllowedPerMinute = 1_000;

    /// <summary>Maps the routes and allows submissions. Default false.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// The most gaps and suggestions that wait in one project; a report of a gap that already waits is accepted above it.
    /// Default 500; between 1 and <see cref="MaxAllowedWaitingPerProject"/>.
    /// </summary>
    public int MaxWaitingPerProject { get; set; } = DefaultMaxWaitingPerProject;

    /// <summary>
    /// The most gaps and suggestions one caller submits in a minute, on each instance; host code that runs without a request
    /// is one caller. Default 30; between 1 and <see cref="MaxAllowedPerMinute"/>.
    /// </summary>
    public int MaxPerMinute { get; set; } = DefaultMaxPerMinute;
}

/// <summary>
/// Uploading Markdown and Word files as project documents. The switch is a deployment lock no Admin setting lifts: while it
/// is off the routes are not mapped, and no upload source is created and no file uploaded, read or deleted, whoever asks.
/// The limits bound what one source may store, as for a push source.
/// </summary>
public sealed class KnowledgeSourceUploadOptions
{
    public const int DefaultMaxFileBytes = 10 * 1024 * 1024;

    /// <summary>The largest <see cref="MaxFileBytes"/> accepted: a file is held in memory while it is stored and read.</summary>
    public const int MaxAllowedFileBytes = 20 * 1024 * 1024;

    public const int DefaultMaxDocumentBytes = 512 * 1024;

    public const int MaxAllowedDocumentBytes = 4 * 1024 * 1024;

    public const int DefaultMaxChunksPerDocument = 2_000;

    public const int MaxAllowedChunksPerDocument = 50_000;

    public const int DefaultMaxDocumentsPerSource = 2_000;

    public const int MaxAllowedDocumentsPerSource = 100_000;

    public const long DefaultMaxSourceBytes = 50L * 1024 * 1024;

    public const long MaxAllowedSourceBytes = 1024L * 1024 * 1024;

    /// <summary>Maps the upload routes and allows upload sources. Default false.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// The largest file, in bytes. Default 10 MiB; between 1 and <see cref="MaxAllowedFileBytes"/>. It also raises the
    /// request body limit of the upload route alone; a lower limit of the host's server still wins.
    /// </summary>
    public int MaxFileBytes { get; set; } = DefaultMaxFileBytes;

    /// <summary>The most text read from one file, in UTF-8 bytes. Default 512 KiB; between 1 and <see cref="MaxAllowedDocumentBytes"/>.</summary>
    public int MaxDocumentBytes { get; set; } = DefaultMaxDocumentBytes;

    /// <summary>The most search chunks one document may make. Default 2,000; between 1 and <see cref="MaxAllowedChunksPerDocument"/>.</summary>
    public int MaxChunksPerDocument { get; set; } = DefaultMaxChunksPerDocument;

    /// <summary>The most characters one document's chunks hold together: 16 times <see cref="MaxDocumentBytes"/>, as for a push source.</summary>
    internal long MaxChunkCharactersPerDocument => KnowledgeSourceOptions.MaxChunkOverlapFactor * MaxDocumentBytes;

    /// <summary>The most live documents one upload source holds. Default 2,000; between 1 and <see cref="MaxAllowedDocumentsPerSource"/>.</summary>
    public int MaxDocumentsPerSource { get; set; } = DefaultMaxDocumentsPerSource;

    /// <summary>The most text one upload source's live documents hold together, in UTF-8 bytes. Default 50 MiB; between 1 and <see cref="MaxAllowedSourceBytes"/>.</summary>
    public long MaxSourceBytes { get; set; } = DefaultMaxSourceBytes;
}

/// <summary>
/// Public websites: their pages are read without credentials, from a sitemap or by following links from a start address
/// within one host. The switch is a deployment lock no Admin setting lifts: while it is off the routes are not mapped, no
/// website source is created, changed, tested or synced, whoever asks, and the nightly job starts none. The hosts and the
/// pages of one sync are bounded by <see cref="KnowledgeSourceOptions.AllowedHosts"/> and
/// <see cref="KnowledgeSourceOptions.MaxPagesPerSync"/>.
/// </summary>
public sealed class KnowledgeSourceWebsiteOptions
{
    public const int DefaultRequestIntervalMilliseconds = 500;

    /// <summary>The shortest <see cref="RequestIntervalMilliseconds"/> accepted.</summary>
    public const int MinRequestIntervalMilliseconds = 100;

    public const int MaxRequestIntervalMilliseconds = 60_000;

    /// <summary>Maps the website routes and allows website sources. Default false.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// The time between two requests to one host, in milliseconds, for all website sources of a process together. Default 500;
    /// between <see cref="MinRequestIntervalMilliseconds"/> and <see cref="MaxRequestIntervalMilliseconds"/>. A longer
    /// <c>Crawl-delay</c> in the site's robots.txt wins.
    /// </summary>
    public int RequestIntervalMilliseconds { get; set; } = DefaultRequestIntervalMilliseconds;
}

/// <summary>
/// Refuses at startup an <see cref="KnowledgeSourceOptions.AllowedHosts"/> entry that is not a site host name (named by
/// its position, never its value) and a <see cref="KnowledgeSourceOptions.MaxPagesPerSync"/> or a push, question-and-answer, suggestion or
/// upload or website limit out of range, and suggestions that are on without question-and-answer pairs.
/// </summary>
internal sealed class KnowledgeSourceOptionsValidator : IValidateOptions<KnowledgeSourceOptions>
{
    public ValidateOptionsResult Validate(string? name, KnowledgeSourceOptions options)
    {
        var failures = new List<string>();

        var invalid = options.AllowedHosts
            .Select((x, i) => (Entry: x, Index: i))
            .Where(x => !IsHostPattern(x.Entry))
            .Select(x => x.Index)
            .ToList();
        if (invalid.Count > 0)
        {
            failures.Add(
                $"{KnowledgeSourceOptions.SectionName}:{nameof(KnowledgeSourceOptions.AllowedHosts)} entries {string.Join(", ", invalid)} are not site host names: use a host name or *.example.com (at least two labels after *.), without a scheme, port, path or IP address.");
        }

        if (options.MaxPagesPerSync is < 1 or > KnowledgeSourceOptions.MaxAllowedPagesPerSync)
        {
            failures.Add(
                $"{KnowledgeSourceOptions.SectionName}:{nameof(KnowledgeSourceOptions.MaxPagesPerSync)} must be between 1 and {KnowledgeSourceOptions.MaxAllowedPagesPerSync}.");
        }

        RequireRange(failures, nameof(KnowledgeSourceOptions.Push), nameof(KnowledgeSourcePushOptions.MaxDocumentBytes), options.Push.MaxDocumentBytes, KnowledgeSourcePushOptions.MaxAllowedDocumentBytes);
        RequireRange(failures, nameof(KnowledgeSourceOptions.Push), nameof(KnowledgeSourcePushOptions.MaxChunksPerDocument), options.Push.MaxChunksPerDocument, KnowledgeSourcePushOptions.MaxAllowedChunksPerDocument);
        RequireRange(failures, nameof(KnowledgeSourceOptions.Push), nameof(KnowledgeSourcePushOptions.MaxDocumentsPerSource), options.Push.MaxDocumentsPerSource, KnowledgeSourcePushOptions.MaxAllowedDocumentsPerSource);
        RequireRange(failures, nameof(KnowledgeSourceOptions.Push), nameof(KnowledgeSourcePushOptions.MaxSourceBytes), options.Push.MaxSourceBytes, KnowledgeSourcePushOptions.MaxAllowedSourceBytes);
        RequireRange(
            failures,
            nameof(KnowledgeSourceOptions.QuestionAnswers),
            nameof(KnowledgeSourceQuestionAnswerOptions.MaxAnswerLength),
            options.QuestionAnswers.MaxAnswerLength,
            KnowledgeSourceQuestionAnswerOptions.MaxAllowedAnswerLength);
        RequireRange(
            failures,
            nameof(KnowledgeSourceOptions.QuestionAnswers),
            nameof(KnowledgeSourceQuestionAnswerOptions.MaxPairsPerProject),
            options.QuestionAnswers.MaxPairsPerProject,
            KnowledgeSourceQuestionAnswerOptions.MaxAllowedPairsPerProject);
        RequireRange(
            failures,
            nameof(KnowledgeSourceOptions.Suggestions),
            nameof(KnowledgeSourceSuggestionOptions.MaxWaitingPerProject),
            options.Suggestions.MaxWaitingPerProject,
            KnowledgeSourceSuggestionOptions.MaxAllowedWaitingPerProject);
        RequireRange(
            failures,
            nameof(KnowledgeSourceOptions.Suggestions),
            nameof(KnowledgeSourceSuggestionOptions.MaxPerMinute),
            options.Suggestions.MaxPerMinute,
            KnowledgeSourceSuggestionOptions.MaxAllowedPerMinute);
        if (options.Suggestions.Enabled && !options.QuestionAnswers.Enabled)
        {
            failures.Add(
                $"{KnowledgeSourceOptions.SectionName}:{nameof(KnowledgeSourceOptions.Suggestions)}:{nameof(KnowledgeSourceSuggestionOptions.Enabled)} needs {KnowledgeSourceOptions.SectionName}:{nameof(KnowledgeSourceOptions.QuestionAnswers)}:{nameof(KnowledgeSourceQuestionAnswerOptions.Enabled)}: an accepted suggestion becomes a question-and-answer pair.");
        }

        RequireRange(failures, nameof(KnowledgeSourceOptions.Upload), nameof(KnowledgeSourceUploadOptions.MaxFileBytes), options.Upload.MaxFileBytes, KnowledgeSourceUploadOptions.MaxAllowedFileBytes);
        RequireRange(failures, nameof(KnowledgeSourceOptions.Upload), nameof(KnowledgeSourceUploadOptions.MaxDocumentBytes), options.Upload.MaxDocumentBytes, KnowledgeSourceUploadOptions.MaxAllowedDocumentBytes);
        RequireRange(failures, nameof(KnowledgeSourceOptions.Upload), nameof(KnowledgeSourceUploadOptions.MaxChunksPerDocument), options.Upload.MaxChunksPerDocument, KnowledgeSourceUploadOptions.MaxAllowedChunksPerDocument);
        RequireRange(failures, nameof(KnowledgeSourceOptions.Upload), nameof(KnowledgeSourceUploadOptions.MaxDocumentsPerSource), options.Upload.MaxDocumentsPerSource, KnowledgeSourceUploadOptions.MaxAllowedDocumentsPerSource);
        RequireRange(failures, nameof(KnowledgeSourceOptions.Upload), nameof(KnowledgeSourceUploadOptions.MaxSourceBytes), options.Upload.MaxSourceBytes, KnowledgeSourceUploadOptions.MaxAllowedSourceBytes);
        if (options.Website.RequestIntervalMilliseconds is < KnowledgeSourceWebsiteOptions.MinRequestIntervalMilliseconds or > KnowledgeSourceWebsiteOptions.MaxRequestIntervalMilliseconds)
        {
            failures.Add(
                $"{KnowledgeSourceOptions.SectionName}:{nameof(KnowledgeSourceOptions.Website)}:{nameof(KnowledgeSourceWebsiteOptions.RequestIntervalMilliseconds)} must be between {KnowledgeSourceWebsiteOptions.MinRequestIntervalMilliseconds} and {KnowledgeSourceWebsiteOptions.MaxRequestIntervalMilliseconds}.");
        }

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }

    private static void RequireRange(List<string> failures, string section, string setting, long value, long max)
    {
        if (value < 1 || value > max)
        {
            failures.Add($"{KnowledgeSourceOptions.SectionName}:{section}:{setting} must be between 1 and {max}.");
        }
    }

    private static bool IsHostPattern(string? entry)
    {
        if (string.IsNullOrWhiteSpace(entry))
        {
            return false;
        }

        var host = entry.Trim();
        if (host.StartsWith("*.", StringComparison.Ordinal))
        {
            var domain = host[2..];

            return !DataSourceHostName.IsIpAddress(domain)
                && DataSourceHostName.Name(domain) is { } name
                && name.Contains('.');
        }

        return !DataSourceHostName.IsIpAddress(host) && DataSourceHostName.Name(host) != null;
    }
}

/// <summary>
/// The regulated profile's knowledge-source host list, judged on the bound options: a switch or host list the host set in
/// code counts as one set in <c>Beacon:KnowledgeSources</c>. Registered with <c>TryAddEnumerable</c>.
/// </summary>
internal sealed class KnowledgeSourceProfileSettings(IOptions<KnowledgeSourceOptions> options) : IRegulatedProfileBoundSettings
{
    public bool? Holds(string setting)
    {
        return setting == RegulatedProfile.KnowledgeSourceAllowedHostsKey
            ? options.Value.MeetsRegulatedProfile
            : null;
    }
}
