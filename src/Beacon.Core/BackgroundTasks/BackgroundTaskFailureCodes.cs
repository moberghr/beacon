using Beacon.Core.KnowledgeSources;
using Beacon.Core.KnowledgeSources.Websites;
using Beacon.Core.Models;

namespace Beacon.Core.BackgroundTasks;

/// <summary>
/// Why a background task failed, as stored on it and shown to the caller. A code, never the exception's message: a message
/// can carry SQL, names or connection details (§1.11).
/// </summary>
public static class BackgroundTaskFailureCodes
{
    /// <summary>It stayed queued or running past its kind's limit and was given up when the next one started.</summary>
    public const string Abandoned = "abandoned";

    /// <summary>The host's job runner refused it.</summary>
    public const string EnqueueFailed = "enqueue_failed";

    /// <summary>No executor is registered for its kind.</summary>
    public const string NoExecutor = "no_executor";

    public const string Cancelled = "cancelled";

    /// <summary>Another run of the same work was in progress (a skipped task: that run's result is the current one).</summary>
    public const string Busy = "busy";

    public const string DataSourceDisabled = "data_source_disabled";

    public const string InsecureTransport = "insecure_transport";

    public const string NotFound = "not_found";

    /// <summary>The caller, or for a task the user who started it, may not (or may no longer) do the work.</summary>
    public const string Forbidden = "forbidden";

    /// <summary>The actor thought recently; think cycles run at most once per cooldown (a skipped task).</summary>
    public const string Cooldown = "cooldown";

    /// <summary>One of the actor's plans waits for a decision, so it proposes nothing new (a skipped task).</summary>
    public const string PlanPending = "plan_pending";

    /// <summary>The actor was paused or archived before the task ran (a skipped task).</summary>
    public const string Inactive = "inactive";

    /// <summary>The work ran and failed; its own record says why (for a migration run, the run's history row).</summary>
    public const string RunFailed = "run_failed";

    /// <summary>An external site (a knowledge source's) refused the stored credentials (HTTP 401).</summary>
    public const string SiteUnauthorized = "site_unauthorized";

    /// <summary>An external site refused the account the request (HTTP 403).</summary>
    public const string SiteForbidden = "site_forbidden";

    /// <summary>An external site could not be reached or did not answer in time.</summary>
    public const string SiteUnreachable = "site_unreachable";

    /// <summary>An external site kept limiting requests (HTTP 429 or 503 after the client's retries).</summary>
    public const string SiteRateLimited = "site_rate_limited";

    /// <summary>An external site's answer was not in the expected form, or too large or too slow to read.</summary>
    public const string SiteMalformed = "site_malformed";

    /// <summary>An external site answered with another error status (the server log has the status code).</summary>
    public const string SiteError = "site_error";

    /// <summary>A website redirects to an address its source does not cover, often another host.</summary>
    public const string SiteMoved = "site_moved";

    /// <summary>A website's robots.txt does not let Beacon read the source's address.</summary>
    public const string SiteRobotsDisallowed = "site_robots_disallowed";

    /// <summary>A website's robots.txt could not be read, so nothing else was.</summary>
    public const string SiteRobotsUnreadable = "site_robots_unreadable";

    /// <summary>No page of a website had any text: it often needs JavaScript, which Beacon does not run.</summary>
    public const string SiteNoText = "site_no_text";

    /// <summary>A website's sitemap lists no page on its own host.</summary>
    public const string SiteNoPages = "site_no_pages";

    /// <summary>
    /// Beacon's outbound policy refused the site (its host is not allowed or resolves to a refused address), or the stored
    /// source names a value the client refuses.
    /// </summary>
    public const string HostNotAllowed = "host_not_allowed";

    /// <summary>Anything else; the server log has the details.</summary>
    public const string Failed = "failed";

    /// <summary>The code for an exception a task failed with.</summary>
    public static string Of(Exception exception) => exception switch
    {
        BackgroundTaskFailedException failed => failed.FailureCode,
        OperationCanceledException => Cancelled,
        BeaconRateLimitedException => Busy,
        DataSourceDisabledException => DataSourceDisabled,
        DataSourceTransportException => InsecureTransport,
        BeaconNotFoundException => NotFound,
        BeaconForbiddenException => Forbidden,
        ConfluenceRequestException site => SiteCodeOf(site),
        WebsiteRequestException site => SiteCodeOf(site),
        KnowledgeSourceRefusedException => HostNotAllowed,
        _ => Failed
    };

    private static string SiteCodeOf(ConfluenceRequestException exception) => exception.Kind switch
    {
        ConfluenceFailureKind.Unreachable or ConfluenceFailureKind.TimedOut => SiteUnreachable,
        ConfluenceFailureKind.Unreadable or ConfluenceFailureKind.Malformed => SiteMalformed,
        _ => SiteCodeOf(exception.StatusCode)
    };

    private static string SiteCodeOf(WebsiteRequestException exception) => exception.Kind switch
    {
        WebsiteFailureKind.Unreachable or WebsiteFailureKind.TimedOut => SiteUnreachable,
        WebsiteFailureKind.Unreadable or WebsiteFailureKind.Malformed => SiteMalformed,
        WebsiteFailureKind.Moved => SiteMoved,
        WebsiteFailureKind.RobotsDisallowed => SiteRobotsDisallowed,
        WebsiteFailureKind.RobotsUnreadable => SiteRobotsUnreadable,
        WebsiteFailureKind.NoText => SiteNoText,
        WebsiteFailureKind.NoPages => SiteNoPages,
        _ => SiteCodeOf(exception.StatusCode)
    };

    private static string SiteCodeOf(int? statusCode) => statusCode switch
    {
        401 => SiteUnauthorized,
        403 => SiteForbidden,
        429 or 503 => SiteRateLimited,
        _ => SiteError
    };
}

/// <summary>
/// Thrown by an executor whose work ran and failed in a way it reports itself (its own record says why): the task is
/// recorded as failed with <see cref="FailureCode"/>, and its job fails too.
/// </summary>
public sealed class BackgroundTaskFailedException(string failureCode)
    : Exception($"The background task failed ({failureCode}).")
{
    public string FailureCode { get; } = failureCode;
}
