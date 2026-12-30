using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.Tokens;
using Moq;
using NUnit.Framework;
using Beacon.Core.Authentication;
using Beacon.Core.Authentication.Providers;
using Beacon.Tests.Common;

namespace Beacon.Tests.Unit;

/// <summary>
/// Bearer validation by an OpenID Connect issuer (<see cref="JwtValidationOptions.Authority"/>): the keys come from the
/// issuer's own discovery document under the JWKS cache's bounds, and only its asymmetrically signed tokens pass.
/// </summary>
[TestFixture]
public class OidcAuthorityValidationTests
{
    private OidcTestProvider _oidc = null!;
    private FakeTimeProvider _time = null!;

    [SetUp]
    public void SetUp()
    {
        _oidc = new OidcTestProvider();
        _time = new FakeTimeProvider();
    }

    [TearDown]
    public void TearDown() => _oidc.Dispose();

    [Test]
    public async Task AnAccessTokenOfTheAuthority_IsValid_WithKeysFoundThroughItsDiscoveryDocument()
    {
        var provider = Provider();

        var first = await provider.ValidateTokenAsync(_oidc.Token());
        var second = await provider.ValidateTokenAsync(_oidc.Token());

        first.Success.Should().BeTrue();
        second.Success.Should().BeTrue();
        ValidatedTokenIdentity.TokenTypeOf(first.TokenPrincipal!).Should().Be("at+jwt");
        _oidc.Requested.Should().Equal(
            [$"{OidcTestProvider.Authority}/.well-known/openid-configuration", "https://keys.example.test/jwks"],
            "both documents are read once and cached together");
    }

    [Test]
    public async Task ATokenThatIsNotTheAuthoritysForThisAudience_IsRefused()
    {
        using var foreignKey = RSA.Create(2048);
        var foreign = new SigningCredentials(new RsaSecurityKey(foreignKey) { KeyId = "k1" }, SecurityAlgorithms.RsaSha256);
        var refused = new Dictionary<string, string>
        {
            ["wrong issuer"] = _oidc.Token(issuer: "https://id.example.test/realms/other"),
            ["issuer with a trailing slash"] = _oidc.Token(issuer: OidcTestProvider.Authority + "/"),
            ["wrong audience"] = _oidc.Token(audience: "another-api"),
            ["expired"] = _oidc.Token(expires: DateTime.UtcNow.AddHours(-1)),
            ["bad signature"] = _oidc.Token(credentials: foreign),
            ["algorithm none"] = _oidc.UnsignedToken(),
            ["symmetric algorithm"] = _oidc.SymmetricToken(),
            ["another token type"] = _oidc.Token(type: "logout+jwt")
        };
        var provider = Provider();

        foreach (var (reason, token) in refused)
        {
            var result = await provider.ValidateTokenAsync(token);

            result.Success.Should().BeFalse(reason);
            result.TokenPrincipal.Should().BeNull(reason);
        }
    }

    [TestCase("""{"issuer":"https://id.example.test/realms/other","jwks_uri":"https://keys.example.test/jwks"}""", "names another issuer")]
    [TestCase("""{"issuer":"https://id.example.test/realms/main/","jwks_uri":"https://keys.example.test/jwks"}""", "names another issuer")]
    [TestCase("""{"issuer":"https://id.example.test/realms/main","jwks_uri":"http://keys.example.test/jwks"}""", "no https jwks_uri")]
    [TestCase("""{"issuer":"https://id.example.test/realms/main"}""", "no https jwks_uri")]
    [TestCase("""[]""", "names another issuer")]
    public async Task ADiscoveryDocumentThatIsNotTheAuthoritys_GivesNoKeys_AndSaysWhyWithoutItsContent(string metadata, string reason)
    {
        _oidc.Metadata = metadata;
        var logger = new Mock<ILogger<JwtExternalApiAuthenticationProvider>>();
        logger.Setup(x => x.IsEnabled(It.IsAny<LogLevel>())).Returns(true);

        var result = await Provider(logger.Object).ValidateTokenAsync(_oidc.Token());

        result.Success.Should().BeFalse();
        result.SigningKeysUnavailable.Should().BeTrue();
        _oidc.Requested.Should().ContainSingle("no key address of such a document is followed");
        var logged = string.Join('\n', logger.Invocations
            .Where(x => x.Method.Name == nameof(ILogger.Log))
            .Select(x => x.Arguments[2].ToString()));
        logged.Should().Contain(reason).And.NotContain("keys.example.test").And.NotContain("realms/other");
    }

    [Test]
    public async Task WhileTheProviderIsDown_CachedKeysServeUntilTheirStalenessBound()
    {
        var provider = Provider();
        await provider.ValidateTokenAsync(_oidc.Token());
        _oidc.IsDown = true;

        _time.Advance(JwksSigningKeyCache.RefreshInterval);
        var stale = await provider.ValidateTokenAsync(_oidc.Token());
        _time.Advance(new JwtValidationOptions().JwksMaximumStaleness);
        var pastStaleness = await provider.ValidateTokenAsync(_oidc.Token());

        stale.Success.Should().BeTrue();
        pastStaleness.SigningKeysUnavailable.Should().BeTrue("keys older than the bound are never used");
    }

    [Test]
    public void AnAuthorityInAnUnsafeCombination_IsRefusedAtStartup()
    {
        Refusal(x => x.SigningKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48))).Should().Contain("SigningKey");
        Refusal(x => x.ValidIssuers = ["https://id.example.test/realms/other"]).Should().Contain("accepted issuers");
        Refusal(x =>
        {
            x.Authority = "http://localhost:8080/realms/main";
            x.ValidIssuers = [x.Authority];
        }).Should().Contain("absolute https URL");

        static string Refusal(Action<JwtValidationOptions> change)
        {
            var options = JwtOptions();
            change(options.Validation);

            return options.Invoking(x => x.Validate()).Should().Throw<InvalidOperationException>().Which.Message;
        }
    }

    private static JwtAuthenticationOptions JwtOptions()
    {
        var options = new JwtAuthenticationOptions();
        OidcTestProvider.Options().ApplyTo(options);
        options.Validate();

        return options;
    }

    private JwtExternalApiAuthenticationProvider Provider(ILogger<JwtExternalApiAuthenticationProvider>? logger = null)
    {
        return new JwtExternalApiAuthenticationProvider(
            new HttpClient(_oidc, disposeHandler: false),
            JwtOptions(),
            logger ?? Mock.Of<ILogger<JwtExternalApiAuthenticationProvider>>(),
            new JwksSigningKeyCache(_time));
    }
}
