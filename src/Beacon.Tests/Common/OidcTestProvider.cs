using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;
using Beacon.Core.Configuration;

namespace Beacon.Tests.Common;

/// <summary>
/// An OpenID Connect provider without a network: its discovery document, its keys and RFC 9068 access tokens signed with
/// an RSA key generated per run. As an <see cref="HttpMessageHandler"/> it answers only its own two addresses.
/// </summary>
internal sealed class OidcTestProvider : HttpMessageHandler
{
    public const string Authority = "https://id.example.test/realms/main";
    public const string Audience = "beacon-mcp";
    public const string Scope = "mcp";
    public const string ClientId = "mcp-client";
    public const string Subject = "f3b1-Subject";

    private const string JwksUri = "https://keys.example.test/jwks";

    private readonly RSA _rsa = RSA.Create(2048);

    public List<string> Requested { get; } = [];

    public bool IsDown { get; set; }

    public string Metadata { get; set; } = $$"""{"issuer":"{{Authority}}","jwks_uri":"{{JwksUri}}"}""";

    public static McpOidcOptions Options(Action<McpOidcOptions>? configure = null)
    {
        var options = new McpOidcOptions
        {
            Authority = Authority,
            Audience = Audience,
            RequiredScopes = [Scope],
            AllowedClientIds = [ClientId]
        };
        configure?.Invoke(options);

        return options;
    }

    /// <summary>The claims of a person's access token, without issuer, audience and times.</summary>
    public static List<Claim> Claims(string subject = Subject, string scope = $"openid {Scope}", string client = ClientId) =>
    [
        new("sub", subject),
        new("scope", scope),
        new("client_id", client)
    ];

    public string Token(
        IEnumerable<Claim>? claims = null,
        string issuer = Authority,
        string audience = Audience,
        string? type = "at+jwt",
        DateTime? expires = null,
        DateTime? issuedAt = null,
        SigningCredentials? credentials = null)
    {
        credentials ??= new SigningCredentials(new RsaSecurityKey(_rsa) { KeyId = "k1" }, SecurityAlgorithms.RsaSha256);
        var end = expires ?? DateTime.UtcNow.AddMinutes(10);
        var iat = new Claim("iat", EpochTime.GetIntDate(issuedAt ?? DateTime.UtcNow).ToString(), ClaimValueTypes.Integer64);
        var token = new JwtSecurityToken(issuer, audience, (claims ?? Claims()).Append(iat), end.AddMinutes(-20), end, credentials);
        if (type == null)
        {
            token.Header.Remove("typ");
        }
        else
        {
            token.Header["typ"] = type;
        }

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    /// <summary>The token's header rewritten to <c>alg: none</c> and its signature dropped.</summary>
    public string UnsignedToken()
    {
        var payload = Token().Split('.')[1];

        return $"{Base64UrlEncoder.Encode("""{"alg":"none","typ":"at+jwt"}""")}.{payload}.";
    }

    /// <summary>Signed with HMAC under the provider's public key, the classic algorithm confusion.</summary>
    public string SymmetricToken()
    {
        var key = new SymmetricSecurityKey(_rsa.ExportSubjectPublicKeyInfo()) { KeyId = "k1" };

        return Token(credentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = request.RequestUri!.ToString();
        Requested.Add(url);
        var body = url switch
        {
            Authority + "/.well-known/openid-configuration" => Metadata,
            JwksUri => Jwks(),
            _ => null
        };

        return Task.FromResult(IsDown || body == null
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _rsa.Dispose();
        }

        base.Dispose(disposing);
    }

    private string Jwks()
    {
        var parameters = _rsa.ExportParameters(false);

        return $$"""{"keys":[{"kty":"RSA","use":"sig","kid":"k1","n":"{{Base64UrlEncoder.Encode(parameters.Modulus)}}","e":"{{Base64UrlEncoder.Encode(parameters.Exponent)}}"}]}""";
    }
}
