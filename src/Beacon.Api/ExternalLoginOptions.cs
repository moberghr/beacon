namespace Beacon.Api;

/// <summary>
/// For hosts that own sign-in (their own login page and auth cookie). The React shell then never
/// renders Beacon's login page: a signed-out user gets a full-page redirect to <see cref="LoginUrl"/> with the page they
/// were on passed as <see cref="ReturnUrlParameter"/>. Beacon cannot end the host's session, so the shell offers Sign out
/// only when <see cref="LogoutUrl"/> says where the host does.
/// </summary>
public sealed class ExternalLoginOptions
{
    /// <summary>The host's login page, e.g. <c>/Account/Login</c>.</summary>
    public required string LoginUrl { get; set; }

    /// <summary>The query-string parameter the host's login page reads the post-login destination from.</summary>
    public string ReturnUrlParameter { get; set; } = "returnUrl";

    /// <summary>
    /// The host's sign-out page, e.g. <c>/Account/Logout</c>: a path of this origin or an absolute http(s) URL. When set,
    /// the shell shows Sign out and sends the browser there with a full-page GET; ending the session is the host's.
    /// <c>null</c> (the default) shows no Sign out.
    /// </summary>
    public string? LogoutUrl { get; set; }

    internal void Validate()
    {
        if (!IsValidLogoutUrl(LogoutUrl))
        {
            throw new InvalidOperationException(
                "ExternalLogin.LogoutUrl must be a path that starts with a single '/', such as /Account/Logout, or an absolute http or https URL.");
        }
    }

    /// <summary>Whether the shell may be sent there to sign out: unset, a path of this origin or an absolute http(s) URL.</summary>
    internal static bool IsValidLogoutUrl(string? url)
    {
        return url == null || IsLocalPath(url) || IsHttpUrl(url);
    }

    // "//host" and "/\host" are other origins to a browser, not paths.
    private static bool IsLocalPath(string url)
    {
        return url.StartsWith('/') && (url.Length == 1 || (url[1] != '/' && url[1] != '\\'));
    }

    private static bool IsHttpUrl(string url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
    }
}
