using Beacon.Core.Authentication;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using NUnit.Framework;

namespace Beacon.Tests.Unit;

/// <summary>
/// <c>Beacon:Authentication:Oidc</c> has one reader, <see cref="OidcAuthenticationOptions.FromConfiguration"/>: the SSO
/// registration, the MCP discovery documents and the sample host's MCP bearer bridge all read the section through it.
/// </summary>
[TestFixture]
public class OidcOptionsReaderTests
{
    [Test]
    public void FromConfiguration_WithoutTheSection_GivesTheDefaults()
    {
        var options = OidcAuthenticationOptions.FromConfiguration(Configuration([]));

        options.Enabled.Should().BeFalse();
        options.CallbackPath.Should().Be("/beacon/signin-oidc");
        options.FrontChannelLogoutPath.Should().Be("/beacon/signout-oidc");
        options.EnableFrontChannelLogout.Should().BeFalse();
        options.Scopes.Should().Equal("openid", "profile", "email");
        options.BlockGuests.Should().BeTrue();
        options.GetEnabledAuthority().Should().BeNull();
    }

    [Test]
    public void FromConfiguration_BindsTheSection()
    {
        var options = OidcAuthenticationOptions.FromConfiguration(Configuration(new()
        {
            [$"{OidcAuthenticationOptions.SectionName}:Enabled"] = "true",
            [$"{OidcAuthenticationOptions.SectionName}:Authority"] = "https://login.example.test/tenant/v2.0/",
            [$"{OidcAuthenticationOptions.SectionName}:ClientId"] = "beacon-client",
            [$"{OidcAuthenticationOptions.SectionName}:McpJwksEndpoint"] = "https://login.example.test/keys",
            [$"{OidcAuthenticationOptions.SectionName}:AllowedTenants:0"] = "tenant",
            [$"{OidcAuthenticationOptions.SectionName}:CallbackPath"] = "/signin-oidc",
            [$"{OidcAuthenticationOptions.SectionName}:FrontChannelLogoutPath"] = "/signout-oidc"
        }));

        options.Enabled.Should().BeTrue();
        options.ClientId.Should().Be("beacon-client");
        options.CallbackPath.Should().Be("/signin-oidc");
        options.FrontChannelLogoutPath.Should().Be("/signout-oidc");
        options.McpJwksEndpoint.Should().Be("https://login.example.test/keys");
        options.AllowedTenants.Should().Equal("tenant");
        options.GetEnabledAuthority().Should().Be("https://login.example.test/tenant/v2.0");
    }

    [Test]
    public void GetEnabledAuthority_WhileSsoIsOff_IsNull()
    {
        var options = OidcAuthenticationOptions.FromConfiguration(Configuration(new()
        {
            [$"{OidcAuthenticationOptions.SectionName}:Enabled"] = "false",
            [$"{OidcAuthenticationOptions.SectionName}:Authority"] = "https://login.example.test/"
        }));

        options.GetEnabledAuthority().Should().BeNull();
    }

    [TestCase("/beacon/signin-oidc")]
    [TestCase("/signin-oidc")]
    [TestCase("/beacon/apis")]
    [TestCase("/beacon/mcpx/callback")]
    [TestCase("/beacon/signin-oidc/")]
    public void Validate_ACallbackPathTheHandlerCanServe_IsAccepted(string path)
    {
        var options = Enabled(x => x.CallbackPath = path);

        options.Invoking(x => x.Validate()).Should().NotThrow();
    }

    [TestCase("signin-oidc")]
    [TestCase("/")]
    [TestCase("")]
    [TestCase("/beacon/api")]
    [TestCase("/beacon/api/sso")]
    [TestCase("/BEACON/MCP/x")]
    [TestCase("/beacon/signout-callback-oidc")]
    [TestCase("/Beacon/Signout-Callback-Oidc")]
    public void Validate_ACallbackPathTheHandlerCannotServe_FailsStartup(string path)
    {
        var options = Enabled(x => x.CallbackPath = path);

        options.Invoking(x => x.Validate())
            .Should().Throw<InvalidOperationException>()
            .WithMessage("*Beacon:Authentication:Oidc:CallbackPath*");
    }

    [TestCase("/beacon/signout-oidc")]
    [TestCase("/signout-oidc")]
    public void Validate_FrontChannelLogoutPath_WhileOn_IsAccepted(string path)
    {
        var options = Enabled(x =>
        {
            x.EnableFrontChannelLogout = true;
            x.FrontChannelLogoutPath = path;
        });

        options.Invoking(x => x.Validate()).Should().NotThrow();
    }

    [TestCase("signout-oidc")]
    [TestCase("/beacon/mcp")]
    [TestCase("/beacon/signout-callback-oidc")]
    [TestCase("/BEACON/SIGNIN-OIDC")]
    public void Validate_FrontChannelLogoutPath_WhileOn_FailsStartupWhenTheHandlerCannotServeIt(string path)
    {
        var options = Enabled(x =>
        {
            x.EnableFrontChannelLogout = true;
            x.FrontChannelLogoutPath = path;
        });

        options.Invoking(x => x.Validate())
            .Should().Throw<InvalidOperationException>()
            .WithMessage("*Beacon:Authentication:Oidc:FrontChannelLogoutPath*");
    }

    [Test]
    public void Validate_FrontChannelLogoutPath_WhileOff_IsNotChecked()
    {
        var options = Enabled(x => x.FrontChannelLogoutPath = "/beacon/signin-oidc");

        options.Invoking(x => x.Validate()).Should().NotThrow();
    }

    [Test]
    public void Validate_PathsThatDifferOnlyByATrailingSlash_AreTwoPathsToTheHandler()
    {
        var options = Enabled(x =>
        {
            x.CallbackPath = "/beacon/signin-oidc/";
            x.EnableFrontChannelLogout = true;
            x.FrontChannelLogoutPath = "/beacon/signin-oidc";
        });

        options.Invoking(x => x.Validate()).Should().NotThrow();
    }

    [Test]
    public void SectionName_IsTheDocumentedSection()
    {
        OidcAuthenticationOptions.SectionName.Should().Be("Beacon:Authentication:Oidc");
    }

    private static OidcAuthenticationOptions Enabled(Action<OidcAuthenticationOptions> configure)
    {
        var options = new OidcAuthenticationOptions
        {
            Enabled = true,
            Authority = "https://login.example.test/",
            ClientId = "beacon-client",
            ClientSecret = "unused-test-value",
            AllowedTenants = ["tenant"]
        };
        configure(options);

        return options;
    }

    private static IConfiguration Configuration(Dictionary<string, string?> values)
    {
        return new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();
    }
}
