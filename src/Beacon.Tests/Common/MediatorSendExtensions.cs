using System.Reflection;
using Warp.Core.Handlers;

namespace Beacon.Tests.Common;

/// <summary>Sends a request whose type is known at run time only; the mediator's own <c>Send</c> takes typed requests.</summary>
internal static class MediatorSendExtensions
{
    private static readonly MethodInfo _sendTyped =
        typeof(MediatorSendExtensions).GetMethod(nameof(SendTypedAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    public static Task<object?> SendObjectAsync(this IMediator mediator, object request, CancellationToken cancellationToken = default)
    {
        var response = request.GetType().GetInterfaces()
            .Single(x => x.IsGenericType && x.GetGenericTypeDefinition() == typeof(IRequest<>))
            .GetGenericArguments()[0];

        return (Task<object?>)_sendTyped.MakeGenericMethod(response).Invoke(null, [mediator, request, cancellationToken])!;
    }

    private static async Task<object?> SendTypedAsync<TResponse>(IMediator mediator, object request, CancellationToken cancellationToken)
    {
        return await mediator.Send((IRequest<TResponse>)request, cancellationToken);
    }
}
