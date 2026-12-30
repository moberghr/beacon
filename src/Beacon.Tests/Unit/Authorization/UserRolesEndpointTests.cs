using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Warp.Core.Handlers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using NUnit.Framework;
using Beacon.Api.Endpoints;
using Beacon.Core.Authorization;
using Beacon.Core.Handlers.Users;
using NoResult = Warp.Core.Handlers.Unit;

namespace Beacon.Tests.Unit.Authorization;

/// <summary>
/// <c>PUT /beacon/api/users/{id}/roles</c> binds the user id and the body's role ids and <c>force</c> into one
/// <see cref="SetUserRolesCommand"/> (§2.1.1); a body without <c>force</c> does not force.
/// </summary>
[TestFixture]
public class UserRolesEndpointTests
{
    [Test]
    public async Task SetUserRoles_SendsTheRoleIdsAndForce_FromTheBody()
    {
        var sent = new List<object>();
        var mediator = new Mock<IMediator>();
        mediator
            .Setup(x => x.Send(It.IsAny<IRequest<NoResult>>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<NoResult>, CancellationToken>((x, _) => sent.Add(x))
            .ReturnsAsync(NoResult.Value);
        await using var app = await StartAsync(mediator.Object);
        var client = app.GetTestClient();

        (await client.PutAsJsonAsync("/beacon/api/users/7/roles", new { roleIds = new[] { 2, 3 }, force = true })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await client.PutAsJsonAsync("/beacon/api/users/7/roles", new { roleIds = new[] { 2 } })).StatusCode.Should().Be(HttpStatusCode.NoContent);

        sent.Should().BeEquivalentTo(
            new object[]
            {
                new SetUserRolesCommand(7, [2, 3], true),
                new SetUserRolesCommand(7, [2], false)
            },
            x => x.WithStrictOrdering().RespectingRuntimeTypes());
    }

    private static async Task<WebApplication> StartAsync(IMediator mediator)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(mediator);
        builder.Services.AddRouting();
        builder.Services.AddAuthorization(x =>
        {
            x.AddPolicy(BeaconApiEndpoints.AdminPolicyName, y => y.RequireAssertion(_ => true));
            foreach (var policy in BeaconPermissions.Policies.Keys)
            {
                x.AddPolicy(policy, y => y.RequireAssertion(_ => true));
            }
        });
        var app = builder.Build();
        app.UseAuthorization();
        app.MapGroup("/beacon/api").MapUsersEndpoints();
        await app.StartAsync();

        return app;
    }
}
