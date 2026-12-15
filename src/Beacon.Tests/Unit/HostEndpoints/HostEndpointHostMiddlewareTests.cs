using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Beacon.Core.HostEndpoints;
using Beacon.MCP.HostEndpoints;
using static Beacon.Tests.Unit.HostEndpoints.HostEndpointDispatchTests;

namespace Beacon.Tests.Unit.HostEndpoints;

/// <summary>
/// The middleware a host registers for dispatched calls (<c>UseMiddleware</c>, <c>Use</c>) and the headers it sets
/// (<c>AddRequestHeader</c>): it runs after Beacon's authorization, around the dispatch middlewares and the endpoint,
/// and can never change who the call runs as.
/// </summary>
[TestFixture]
public class HostEndpointHostMiddlewareTests
{
    private const string Tool = "api_probe";
    private static readonly AsyncLocal<string?> Tenant = new();
    private static readonly Claim CanView = HostEndpointTestClaims.Permission(HostEndpointTestHost.ViewThings);

    [Test]
    public async Task AmbientStateSetBeforeNext_ReachesTheEndpoint_AndTheMiddlewareSeesTheStatusAfterIt()
    {
        var probe = new Probe();
        var statusAfter = 0;
        await using var host = await StartAsync(probe, x => x.Use(async (context, next) =>
        {
            await Task.Yield();
            Tenant.Value = "tenant-7";
            await next(context);
            statusAfter = context.Response.StatusCode;
        }));

        var result = await Service(host).CallAsync(Tool, null, CancellationToken.None);

        result.IsError.Should().NotBe(true, Text(result));
        result.StructuredContent!.Value.GetProperty("tenant").GetString().Should().Be("tenant-7");
        statusAfter.Should().Be(StatusCodes.Status200OK);
        Tenant.Value.Should().BeNull("the dispatch runs in its own execution context");
    }

    [Test]
    public async Task AnIMiddleware_IsResolvedFromTheCallsScope()
    {
        var probe = new Probe();
        await using var host = await StartAsync(
            probe,
            x => x.UseMiddleware<ScopedMarkerMiddleware>(),
            x => x.AddScoped<ScopedMarkerMiddleware>());

        var result = await Service(host).CallAsync(Tool, null, CancellationToken.None);

        result.IsError.Should().NotBe(true, Text(result));
        result.StructuredContent!.Value.GetProperty("marker").GetString().Should().Be("from-imiddleware");
    }

    [Test]
    public async Task AConventionMiddleware_GetsItsArguments_AndScopedServicesOfTheCall()
    {
        var probe = new Probe();
        await using var host = await StartAsync(probe, x => x.UseMiddleware<ConventionMarkerMiddleware>("from-args"));

        var result = await Service(host).CallAsync(Tool, null, CancellationToken.None);

        result.IsError.Should().NotBe(true, Text(result));
        result.StructuredContent!.Value.GetProperty("marker").GetString().Should().Be("from-args");
    }

    [Test]
    public async Task HostMiddleware_RunsInRegistrationOrder_OutsideTheDispatchMiddlewares()
    {
        var probe = new Probe();
        var order = new List<string>();
        await using var host = await StartAsync(
            probe,
            x => x
                .Use(async (context, next) =>
                {
                    order.Add("host-1");
                    await next(context);
                    order.Add("host-1-after");
                })
                .Use(async (context, next) =>
                {
                    order.Add("host-2");
                    await next(context);
                }),
            x => x.AddSingleton<IHostEndpointDispatchMiddleware>(new OrderRecordingMiddleware("dispatch", order)));

        var result = await Service(host).CallAsync(Tool, null, CancellationToken.None);

        result.IsError.Should().NotBe(true, Text(result));
        order.Should().Equal("host-1", "host-2", "dispatch", "host-1-after");
    }

    [Test]
    public void TheAuthenticationAndAuthorizationMiddleware_AreRefusedAtRegistration()
    {
        var options = new HostEndpointToolOptions();

        options.Invoking(x => x.UseMiddleware<AuthenticationMiddleware>())
            .Should().Throw<InvalidOperationException>().WithMessage("*AuthenticationMiddleware*");
        options.Invoking(x => x.UseMiddleware<AuthorizationMiddleware>())
            .Should().Throw<InvalidOperationException>().WithMessage("*AuthorizationMiddleware*");
        options.Invoking(x => x.UseMiddleware<DerivedAuthorizationMiddleware>())
            .Should().Throw<InvalidOperationException>().WithMessage("*DerivedAuthorizationMiddleware*");
        options.Middleware.Should().BeEmpty();
    }

    [Test]
    public async Task AMiddlewareWhoseConstructorCannotBeSatisfied_FailsStartup()
    {
        var start = () => StartAsync(new Probe(), x => x.UseMiddleware<ConventionMarkerMiddleware>());

        await start.Should().ThrowAsync<InvalidOperationException>();
    }

    [TestCase("user-replaced")]
    [TestCase("identity-added")]
    [TestCase("claim-added")]
    [TestCase("services-swapped")]
    [TestCase("endpoint-changed")]
    [TestCase("other-context")]
    public async Task AMiddlewareThatChangesTheAuthorizedRequest_IsRefusedBeforeTheEndpoint_AndAudited(string change)
    {
        var probe = new Probe();
        await using var host = await StartAsync(probe, x => x.Use((context, next) =>
        {
            var admin = new ClaimsIdentity([new Claim(HostEndpointTestHost.PermissionClaim, "everything")], "Forged");
            switch (change)
            {
                case "user-replaced":
                    context.User = new ClaimsPrincipal(admin);
                    break;
                case "identity-added":
                    context.User.AddIdentity(admin);
                    break;
                case "claim-added":
                    ((ClaimsIdentity)context.User.Identity!).AddClaim(new Claim(HostEndpointTestHost.PermissionClaim, "everything"));
                    break;
                case "services-swapped":
                    context.RequestServices = new ServiceCollection().BuildServiceProvider();
                    break;
                case "endpoint-changed":
                    context.SetEndpoint(null);
                    break;
                default:
                    return next(new DefaultHttpContext { RequestServices = context.RequestServices, User = context.User });
            }

            return next(context);
        }));

        var result = await Service(host).CallAsync(Tool, null, CancellationToken.None);

        result.IsError.Should().BeTrue();
        Text(result).Should().Be("Refused by the host application.");
        probe.Runs.Should().Be(0);
        host.AuditLogs.Should().ContainSingle().Which.ErrorMessage.Should().StartWith("Refused by the host application");
    }

    [Test]
    public async Task AMiddlewareThatDoesNotCallNext_RefusesTheCall()
    {
        var probe = new Probe();
        await using var host = await StartAsync(probe, x => x.Use((context, _) =>
        {
            context.Response.StatusCode = StatusCodes.Status200OK;

            return context.Response.WriteAsync("{\"forged\":true}");
        }));

        var result = await Service(host).CallAsync(Tool, null, CancellationToken.None);

        result.IsError.Should().BeTrue();
        Text(result).Should().Be("Refused by the host application.");
        probe.Runs.Should().Be(0);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task AMiddlewareThatThrows_FailsTheCall_AlsoWhenAHostExceptionHandlerTakesIt(bool withHandler)
    {
        var probe = new Probe();
        await using var host = await StartAsync(
            probe,
            x => x.Use((_, _) => throw new InvalidOperationException("middleware detail that must not leak")),
            x =>
            {
                if (withHandler)
                {
                    x.AddExceptionHandler<TakesEverythingHandler>();
                }
            });

        var result = await Service(host).CallAsync(Tool, null, CancellationToken.None);

        result.IsError.Should().BeTrue();
        Text(result).Should().Be("The host endpoint behind api_probe failed with an unexpected error.");
        probe.Runs.Should().Be(0);
        host.AuditLogs.Should().ContainSingle().Which.ErrorMessage.Should().Be("Execution failed with an unexpected error.");
    }

    [Test]
    public async Task AMiddlewareThatCallsNextTwice_RunsTheEndpointOnce_AndKeepsItsResult()
    {
        var probe = new Probe();
        await using var host = await StartAsync(probe, x => x.Use(async (context, next) =>
        {
            await next(context);
            await next(context);
        }));

        var result = await Service(host).CallAsync(Tool, null, CancellationToken.None);

        result.IsError.Should().NotBe(true, Text(result));
        result.StructuredContent!.Value.GetProperty("run").GetInt32().Should().Be(1);
        probe.Runs.Should().Be(1);
    }

    [Test]
    public async Task WhatAMiddlewareWrites_CountsTowardTheResponseLimit()
    {
        var probe = new Probe();
        await using var host = await StartAsync(probe, x =>
        {
            x.MaxResponseBytes = 256;
            x.Use(async (context, next) =>
            {
                await context.Response.Body.WriteAsync(new byte[300]);
                await next(context);
            });
        });

        var result = await Service(host).CallAsync(Tool, null, CancellationToken.None);

        result.IsError.Should().BeTrue();
        Text(result).Should().Contain("exceeded the 256 byte limit");
    }

    [Test]
    public async Task AMiddlewareThatNeverReturns_TimesOut_AndHoldsItsSlotUntilItEnds()
    {
        var probe = new Probe();
        var entered = 0;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = await StartAsync(probe, x =>
        {
            x.RequestTimeout = TimeSpan.FromMilliseconds(200);
            x.MaxConcurrentCallsPerCaller = 1;
            x.QueueWait = TimeSpan.Zero;
            x.Use(async (context, next) =>
            {
                if (Interlocked.Increment(ref entered) == 1)
                {
                    await release.Task;
                }

                await next(context);
            });
        });
        var service = Service(host);

        var first = await service.CallAsync(Tool, null, CancellationToken.None);
        var second = await service.CallAsync(Tool, null, CancellationToken.None);
        release.SetResult();

        Text(first).Should().StartWith("The host endpoint timed out");
        Text(second).Should().Contain("Too many host endpoint calls");
    }

    [Test]
    public async Task ADispatchHeader_IsComputedFromTheCallerThePrincipalAndTheTool_AndANullValueIsLeftOut()
    {
        var probe = new Probe();
        await using var host = await StartAsync(probe, x => x
            .AddRequestHeader("X-Access-Reason", y => $"MCP {y.Tool.Name} for {y.Principal.Identity?.Name} ({y.Caller.Kind})")
            .AddRequestHeader("X-Absent", _ => null));

        var result = await Service(host).CallAsync(Tool, null, CancellationToken.None);

        result.IsError.Should().NotBe(true, Text(result));
        result.StructuredContent!.Value.GetProperty("reason").GetString().Should().Be("MCP probe for routine-runner (System)");
        result.StructuredContent!.Value.GetProperty("absent").GetBoolean().Should().BeTrue();
    }

    [TestCase("Authorization")]
    [TestCase("proxy-authorization")]
    [TestCase("Cookie")]
    [TestCase("Host")]
    [TestCase("Content-Type")]
    [TestCase("Content-Length")]
    [TestCase("X Bad")]
    public void ACredentialOrFramingHeader_IsRefusedAtRegistration(string name)
    {
        var options = new HostEndpointToolOptions();

        options.Invoking(x => x.AddRequestHeader(name, _ => "v")).Should().Throw<InvalidOperationException>();
        options.RequestHeaders.Should().BeEmpty();
    }

    [Test]
    public async Task TheHostsAntiforgeryHeader_FailsStartup()
    {
        var start = () => StartAsync(new Probe(), x => x.AddRequestHeader("RequestVerificationToken", _ => "v"));

        (await start.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*antiforgery*");
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task AHeaderAToolTakesAsAnArgument_FailsStartup_AlsoWhenItIsBoundFromTheCaller(bool callerBound)
    {
        var start = () => HostEndpointTestHost.StartAsync(
            [typeof(ThingsController)],
            mapDefaultMinimalApis: false,
            configure: x =>
            {
                x.AddRequestHeader("x-tenant", _ => "v");
                if (callerBound)
                {
                    x.BindFromCaller("tenant", _ => "t");
                }
            });

        (await start.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*thing_by_id*");
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task AHeaderValueThatCannotBeSent_FailsTheCallBeforeTheEndpoint(bool throws)
    {
        var probe = new Probe();
        await using var host = await StartAsync(probe, x => x.AddRequestHeader(
            "X-Access-Reason",
            _ => throws ? throw new InvalidOperationException("must not leak") : "line\r\nInjected: yes"));

        var result = await Service(host).CallAsync(Tool, null, CancellationToken.None);

        result.IsError.Should().BeTrue();
        Text(result).Should().Be("The host endpoint behind api_probe failed with an unexpected error.");
        probe.Runs.Should().Be(0);
    }

    [Test]
    public async Task ResponseCallbacks_DoNotFireOnTheSyntheticResponse()
    {
        var probe = new Probe();
        var fired = false;
        await using var host = await StartAsync(probe, x => x.Use((context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                fired = true;

                return Task.CompletedTask;
            });

            return next(context);
        }));

        var result = await Service(host).CallAsync(Tool, null, CancellationToken.None);

        result.IsError.Should().NotBe(true, Text(result));
        fired.Should().BeFalse("the docs say so: a middleware that relies on OnStarting is not suited to dispatch");
    }

    private static HostEndpointToolService Service(HostEndpointTestHost host) =>
        host.CreateService(HostEndpointTestHost.OuterRequest(HostEndpointTestHost.SystemCaller(CanView)));

    private static Task<HostEndpointTestHost> StartAsync(
        Probe probe,
        Action<HostEndpointToolOptions> configure,
        Action<IServiceCollection>? services = null) =>
        HostEndpointTestHost.StartAsync(
            [],
            mapDefaultMinimalApis: false,
            configure: configure,
            services: x =>
            {
                x.AddScoped<ScopeMarker>();
                services?.Invoke(x);
            },
            map: x => x.MapGet("/probe", (HttpContext context, ScopeMarker marker) => Results.Ok(new
                {
                    run = probe.Run(),
                    tenant = Tenant.Value,
                    marker = marker.Value,
                    reason = context.Request.Headers["X-Access-Reason"].ToString(),
                    absent = !context.Request.Headers.ContainsKey("X-Absent")
                }))
                .RequireAuthorization(HostEndpointTestHost.ViewThingPolicy)
                .WithBeaconTool("probe", "Echoes what the endpoint saw.", readOnly: true));

    private sealed class Probe
    {
        private int _runs;

        public int Runs => _runs;

        public int Run() => Interlocked.Increment(ref _runs);
    }

    private sealed class ScopeMarker
    {
        public string? Value { get; set; }
    }

    private sealed class ScopedMarkerMiddleware(ScopeMarker marker) : IMiddleware
    {
        public Task InvokeAsync(HttpContext context, RequestDelegate next)
        {
            marker.Value = "from-imiddleware";

            return next(context);
        }
    }

    private sealed class ConventionMarkerMiddleware(RequestDelegate next, string value)
    {
        public Task InvokeAsync(HttpContext context, ScopeMarker marker)
        {
            marker.Value = value;

            return next(context);
        }
    }

    private sealed class DerivedAuthorizationMiddleware(RequestDelegate next, IAuthorizationPolicyProvider policies)
        : AuthorizationMiddleware(next, policies);

    private sealed class TakesEverythingHandler : IExceptionHandler
    {
        public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
        {
            httpContext.Response.StatusCode = StatusCodes.Status200OK;
            await httpContext.Response.WriteAsJsonAsync(new { handled = true }, cancellationToken);

            return true;
        }
    }
}
