using System.Text.Json;

namespace Beacon.Core.Authentication;

/// <summary>
/// Reads an OpenID Connect provider's signing keys by its issuer: the discovery document names them (<c>jwks_uri</c>). Both
/// documents are fetched together through <see cref="JwksSigningKeyCache"/>, so its refresh and staleness bounds hold for
/// the keys' address too.
/// </summary>
internal static class OpenIdMetadata
{
    /// <summary>OpenID Connect Discovery §4: the well-known path follows the issuer, whose own trailing slash is dropped.</summary>
    public static string AddressOf(string authority) => $"{authority.TrimEnd('/')}/.well-known/openid-configuration";

    public static async Task<string> FetchJwksAsync(HttpClient http, string authority, CancellationToken cancellationToken)
    {
        var document = await http.GetStringAsync(AddressOf(authority), cancellationToken);

        return await http.GetStringAsync(JwksUriOf(document, authority), cancellationToken);
    }

    internal static Uri JwksUriOf(string document, string authority)
    {
        using var json = JsonDocument.Parse(document);

        // §4.3: a document that names another issuer is not this provider's, whatever address served it.
        if (!string.Equals(StringOf(json.RootElement, "issuer"), authority, StringComparison.Ordinal))
        {
            throw new OpenIdMetadataException("the discovery document names another issuer than the configured authority (compared exactly, a trailing slash included)");
        }

        if (!Uri.TryCreate(StringOf(json.RootElement, "jwks_uri"), UriKind.Absolute, out var jwksUri) || jwksUri.Scheme != Uri.UriSchemeHttps)
        {
            throw new OpenIdMetadataException("the discovery document has no https jwks_uri");
        }

        return jwksUri;
    }

    private static string? StringOf(JsonElement root, string name)
    {
        return root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }
}

/// <summary>The provider's discovery document cannot be used. <see cref="Reason"/> is a fixed text, safe to log.</summary>
internal sealed class OpenIdMetadataException(string reason) : Exception(reason)
{
    public string Reason { get; } = reason;
}
