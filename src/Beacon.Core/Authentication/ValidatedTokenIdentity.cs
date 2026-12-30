using System.Security.Claims;

namespace Beacon.Core.Authentication;

/// <summary>
/// The raw claims of a bearer token Beacon validated, with the token's JOSE header <c>typ</c>. The header is kept beside the
/// claims, never as one, so a token cannot state its own type in its payload.
/// </summary>
internal sealed class ValidatedTokenIdentity(IEnumerable<Claim> claims, string? tokenType) : ClaimsIdentity(claims, "Bearer")
{
    public string? TokenType { get; } = tokenType;

    /// <summary>The validated header type; null when the token had none or Beacon did not validate <paramref name="token"/> itself.</summary>
    public static string? TokenTypeOf(ClaimsPrincipal token)
    {
        return (token.Identity as ValidatedTokenIdentity)?.TokenType;
    }
}
