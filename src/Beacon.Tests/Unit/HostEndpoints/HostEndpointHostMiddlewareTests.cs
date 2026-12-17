using System.Reflection;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Beacon.Core.HostEndpoints;
using Beacon.Core.Mcp;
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
    [TestCase("claim-value-type-changed")]
    [TestCase("label-changed")]
    [TestCase("name-claim-type-changed")]
    [TestCase("route-values-changed")]
    [TestCase("services-swapped")]
    [TestCase("endpoint-changed")]
    [TestCase("other-context")]
    public async Task AMiddlewareThatChangesTheAuthorizedRequest_IsRefusedBeforeTheEndpoint_AndAudited(string change)
    {
        var probe = new Probe();
        await using var host = await StartAsync(probe, x => x.Use((context, next) =>
        {
            if (change == "other-context")
            {
                return next(new DefaultHttpContext { RequestServices = context.RequestServices, User = context.User });
            }

            ChangeTheAuthorizedRequest(context, change);

            return next(context);
        }));

        var result = await Service(host).CallAsync(Tool, null, CancellationToken.None);

        result.IsError.Should().BeTrue();
        Text(result).Should().Be("Refused by the host application.");
        probe.Runs.Should().Be(0);
        host.AuditLogs.Should().ContainSingle().Which.ErrorMessage.Should().StartWith("Refused by the host application");
    }

    // The dispatch middlewares run after the host middleware's check: the request is compared again right before the endpoint.
    [TestCase("user-replaced")]
    [TestCase("claim-added")]
    [TestCase("name-claim-type-changed")]
    [TestCase("route-values-changed")]
    [TestCase("services-swapped")]
    [TestCase("endpoint-changed")]
    public async Task ADispatchMiddlewareThatChangesTheAuthorizedRequest_IsRefusedBeforeTheEndpoint_AndAudited(string change)
    {
        var probe = new Probe();
        await using var host = await StartAsync(
            probe,
            _ => { },
            x => x.AddSingleton<IHostEndpointDispatchMiddleware>(new ChangingDispatchMiddleware(change)));

        var result = await Service(host).CallAsync(Tool, null, CancellationToken.None);

        result.IsError.Should().BeTrue();
        Text(result).Should().Be("Refused by the host application.");
        probe.Runs.Should().Be(0);
        host.AuditLogs.Should().ContainSingle().Which.ErrorMessage.Should().StartWith("Refused by the host application");
    }

    [TestCase("host")]
    [TestCase("dispatch")]
    public async Task AMiddlewareThatDropsNext_KeepsTheSlotUntilTheEndpointEnds_AndReturnsItsAnswer(string where)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runs = 0;
        await using var host = await HostEndpointTestHost.StartAsync(
            [],
            mapDefaultMinimalApis: false,
            configure: x =>
            {
                x.MaxConcurrentCallsPerCaller = 1;
                x.QueueWait = TimeSpan.Zero;
                x.RequestTimeout = TimeSpan.FromSeconds(5);
                if (where == "host")
                {
                    x.Use((context, next) =>
                    {
                        _ = next(context);

                        return Task.CompletedTask;
                    });
                }
            },
            services: x =>
            {
                if (where == "dispatch")
                {
                    x.AddSingleton<IHostEndpointDispatchMiddleware, DroppingDispatchMiddleware>();
                }
            },
            map: x => x.MapGet("/held", async () =>
                {
                    Interlocked.Increment(ref runs);
                    started.TrySetResult();
                    await release.Task;

                    return Results.Ok(new { done = true });
                })
                .RequireAuthorization(HostEndpointTestHost.ViewThingPolicy)
                .WithBeaconTool("held", "Waits for the test.", readOnly: true));
        var service = Service(host);

        var first = service.CallAsync("api_held", null, CancellationToken.None);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = await service.CallAsync("api_held", null, CancellationToken.None);
        release.SetResult();
        var firstResult = await first;

        Text(second).Should().Contain("Too many host endpoint calls");
        firstResult.IsError.Should().NotBe(true, Text(firstResult));
        firstResult.StructuredContent!.Value.GetProperty("done").GetBoolean().Should().BeTrue();
        runs.Should().Be(1);
    }

    // The endpoint throws after the pipeline returned: nothing awaited it, and the call is still a failure, never a 200.
    [TestCase("host")]
    [TestCase("dispatch")]
    public async Task AMiddlewareThatDropsNext_FailsAWriteCall_WhenTheEndpointThrowsAfterTheMiddlewareReturned(string where)
    {
        var runs = 0;
        await using var host = await HostEndpointTestHost.StartAsync(
            [],
            mapDefaultMinimalApis: false,
            configure: x =>
            {
                x.AllowWriteTools = true;
                x.RequestTimeout = TimeSpan.FromSeconds(5);
                if (where == "host")
                {
                    x.Use((context, next) =>
                    {
                        _ = next(context);

                        return Task.CompletedTask;
                    });
                }
            },
            services: x =>
            {
                if (where == "dispatch")
                {
                    x.AddSingleton<IHostEndpointDispatchMiddleware, DroppingDispatchMiddleware>();
                }
            },
            map: x => x.MapPost("/fails-late", async () =>
                {
                    Interlocked.Increment(ref runs);
                    await Task.Delay(100);

                    throw new InvalidOperationException("endpoint detail that must not leak");
                })
                .RequireAuthorization(HostEndpointTestHost.ViewThingPolicy)
                .WithBeaconTool("fails_late", "Fails after its middleware returned.", readOnly: false));
        var service = host.CreateService(HostEndpointTestHost.OuterRequest(HostEndpointTestHost.UserCaller(null, CanView)));

        var result = await service.CallAsync("api_fails_late", null, CancellationToken.None);

        result.IsError.Should().BeTrue();
        Text(result).Should().Be("The host endpoint behind api_fails_late failed with an unexpected error." + HostEndpointToolService.WriteOutcomeUnknown);
        runs.Should().Be(1);
        var row = host.AuditLogs.Should().ContainSingle().Subject;
        row.Tool.Should().Be("api_fails_late:write");
        row.ErrorMessage.Should().Be("Execution failed with an unexpected error." + HostEndpointToolService.WriteOutcomeUnknown);
    }

    [Test]
    public async Task ADispatchMiddlewareThatReturnsNoTask_FailsTheCall_AndReleasesItsSlot()
    {
        var probe = new Probe();
        await using var host = await StartAsync(
            probe,
            x =>
            {
                x.MaxConcurrentCallsPerCaller = 1;
                x.QueueWait = TimeSpan.Zero;
            },
            x => x.AddSingleton<IHostEndpointDispatchMiddleware, NoTaskDispatchMiddleware>());
        var service = Service(host);

        var first = await service.CallAsync(Tool, null, CancellationToken.None);
        var second = await service.CallAsync(Tool, null, CancellationToken.None);

        Text(first).Should().Be("The host endpoint behind api_probe failed with an unexpected error.");
        Text(second).Should().Be(Text(first), "the first call's slot was released, so the second ran (and failed the same way)");
        probe.Runs.Should().Be(0);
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
    [TestCase("Transfer-Encoding")]
    [TestCase("Forwarded")]
    [TestCase("X-Forwarded-For")]
    [TestCase("x-forwarded-proto")]
    [TestCase("X-HTTP-Method-Override")]
    [TestCase("X Bad")]
    public void ACredentialFramingForwardingOrMethodOverrideHeader_IsRefusedAtRegistration(string name)
    {
        var options = new HostEndpointToolOptions();

        options.Invoking(x => x.AddRequestHeader(name, _ => "v")).Should().Throw<InvalidOperationException>();
        options.RequestHeaders.Should().BeEmpty();
    }

    [TestCase("X-Forwarded-Host")]
    [TestCase("X-HTTP-Method-Override")]
    [TestCase("Forwarded")]
    public async Task AForwardingOrMethodOverrideHeader_CannotBeAToolArgument(string header)
    {
        var start = () => HostEndpointTestHost.StartAsync(
            [],
            mapDefaultMinimalApis: false,
            map: x => (header switch
            {
                "Forwarded" => x.MapGet("/headed", ([FromHeader(Name = "Forwarded")] string? value) => Results.Ok(new { value })),
                "X-Forwarded-Host" => x.MapGet("/headed", ([FromHeader(Name = "X-Forwarded-Host")] string? value) => Results.Ok(new { value })),
                _ => x.MapGet("/headed", ([FromHeader(Name = "X-HTTP-Method-Override")] string? value) => Results.Ok(new { value }))
            })
                .RequireAuthorization(HostEndpointTestHost.ViewThingPolicy)
                .WithBeaconTool("headed", "Echoes a header.", readOnly: true));

        (await start.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain(header);
    }

    [Test]
    public async Task AHeaderArgumentWithAControlCharacter_IsRefusedAsInvalidArguments_BeforeTheEndpoint_AndAudited()
    {
        var runs = 0;
        await using var host = await HostEndpointTestHost.StartAsync(
            [],
            mapDefaultMinimalApis: false,
            map: x => x.MapGet("/headed", ([FromHeader(Name = "X-Region")] string? region) =>
                {
                    Interlocked.Increment(ref runs);

                    return Results.Ok(new { region });
                })
                .RequireAuthorization(HostEndpointTestHost.ViewThingPolicy)
                .WithBeaconTool("headed", "Echoes a header.", readOnly: true));

        var result = await Service(host).CallAsync("api_headed", Args(new { region = "eu\r\nX-Injected: yes" }), CancellationToken.None);

        result.IsError.Should().BeTrue();
        Text(result).Should().StartWith("Invalid arguments:").And.Contain("'region'").And.Contain("control character");
        runs.Should().Be(0);
        host.AuditLogs.Should().ContainSingle().Which.ErrorMessage.Should().StartWith("Invalid arguments:");
    }

    // The path a real request would carry once the server decoded it: the route values as sent, never their escaped form
    // (the builder's URL-encoded path becomes the request's through PathString's string conversion, FromUriComponent).
    [Test]
    public async Task TheDispatchedPath_IsTheDecodedPath_ARealRequestWouldCarry()
    {
        const string name = "q1 report %2e%2e.json";
        await using var host = await HostEndpointTestHost.StartAsync(
            [],
            mapDefaultMinimalApis: false,
            map: x => x.MapGet("/files/{name}", (HttpContext context, string name) => Results.Ok(new { name, path = context.Request.Path.Value }))
                .RequireAuthorization(HostEndpointTestHost.ViewThingPolicy)
                .WithBeaconTool("file", "One file.", readOnly: true));

        var result = await Service(host).CallAsync("api_file", Args(new { name }), CancellationToken.None);

        result.IsError.Should().NotBe(true, Text(result));
        var body = result.StructuredContent!.Value;
        body.GetProperty("name").GetString().Should().Be(name);
        body.GetProperty("path").GetString().Should().Be("/files/" + name);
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

    // Changes the request Beacon authorized in place, as a careless or hostile middleware could.
    private static void ChangeTheAuthorizedRequest(HttpContext context, string change)
    {
        var identity = (ClaimsIdentity)context.User.Identity!;
        switch (change)
        {
            case "user-replaced":
                context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(HostEndpointTestHost.PermissionClaim, "everything")], "Forged"));
                break;
            case "identity-added":
                context.User.AddIdentity(new ClaimsIdentity([new Claim(HostEndpointTestHost.PermissionClaim, "everything")], "Forged"));
                break;
            case "claim-added":
                identity.AddClaim(new Claim(HostEndpointTestHost.PermissionClaim, "everything"));
                break;
            case "claim-value-type-changed":
                // The last claim again, same type, value and issuer, at the same place: only its value type differs.
                var last = identity.Claims.Last();
                identity.RemoveClaim(last);
                identity.AddClaim(new Claim(last.Type, last.Value, ClaimValueTypes.Integer, last.Issuer, last.OriginalIssuer));
                break;
            case "label-changed":
                identity.Label = "forged";
                break;
            case "name-claim-type-changed":
                typeof(ClaimsIdentity)
                    .GetField("_nameClaimType", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(identity, HostEndpointTestHost.PermissionClaim);
                break;
            case "route-values-changed":
                context.Request.RouteValues["id"] = "42";
                break;
            case "services-swapped":
                context.RequestServices = new ServiceCollection().BuildServiceProvider();
                break;
            case "endpoint-changed":
                context.SetEndpoint(null);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(change), change, null);
        }
    }

    private sealed class ChangingDispatchMiddleware(string change) : IHostEndpointDispatchMiddleware
    {
        public Task InvokeAsync(HttpContext syntheticContext, McpCaller caller, Func<Task> next, CancellationToken cancellationToken)
        {
            ChangeTheAuthorizedRequest(syntheticContext, change);

            return next();
        }
    }

    // Starts the rest of the call and returns at once, without awaiting it.
    private sealed class DroppingDispatchMiddleware : IHostEndpointDispatchMiddleware
    {
        public Task InvokeAsync(HttpContext syntheticContext, McpCaller caller, Func<Task> next, CancellationToken cancellationToken)
        {
            _ = next();

            return Task.CompletedTask;
        }
    }

    // Returns no task at all, as a careless host middleware could.
    private sealed class NoTaskDispatchMiddleware : IHostEndpointDispatchMiddleware
    {
        public Task InvokeAsync(HttpContext syntheticContext, McpCaller caller, Func<Task> next, CancellationToken cancellationToken) => null!;
    }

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
