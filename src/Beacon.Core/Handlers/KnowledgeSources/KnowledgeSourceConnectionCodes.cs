using Beacon.Core.KnowledgeSources;

namespace Beacon.Core.Handlers.KnowledgeSources;

/// <summary>What a knowledge source's connection test answers (<see cref="TestKnowledgeSourceResult.Status"/>): codes, never a value.</summary>
public static class KnowledgeSourceConnectionCodes
{
    public const string Ok = "ok";

    /// <summary>The site refused the credentials.</summary>
    public const string Unauthorized = "unauthorized";

    /// <summary>The account may not read what was asked.</summary>
    public const string Forbidden = "forbidden";

    /// <summary>A space (or the site's API) was not found.</summary>
    public const string NotFound = "not_found";

    /// <summary>The site could not be reached or did not answer in time.</summary>
    public const string Unreachable = "unreachable";

    /// <summary>The site answered with something that is not Confluence's answer.</summary>
    public const string UnexpectedResponse = "unexpected_response";

    /// <summary>The stored credentials could not be read; nothing was sent.</summary>
    public const string CredentialsUnreadable = KnowledgeSourceSyncCodes.CredentialsUnreadable;

    public static string Of(ConfluenceConnectionStatus status) => status switch
    {
        ConfluenceConnectionStatus.Ok => Ok,
        ConfluenceConnectionStatus.Unauthorized => Unauthorized,
        ConfluenceConnectionStatus.Forbidden => Forbidden,
        ConfluenceConnectionStatus.NotFound => NotFound,
        ConfluenceConnectionStatus.Unreachable => Unreachable,
        _ => UnexpectedResponse
    };
}
