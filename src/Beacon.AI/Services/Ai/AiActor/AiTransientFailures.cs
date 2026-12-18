using System.Data.Common;
using Beacon.Core.Data;
using Beacon.Core.Exceptions;

namespace Beacon.AI.Services.Ai.AiActor;

/// <summary>
/// Whether a failed AI actor cycle failed on something that may pass, so the actor stays active and the next cycle tries
/// again: a busy LLM queue (<see cref="LlmQueueSaturatedException"/>), a provider failure it marks as passing
/// (<see cref="LlmTransientException"/>), a provider replaced twice while the request waited
/// (<see cref="LlmProviderRetiredException"/>), an HTTP failure with status 408, 429 or 5xx or without a status (no answer), a
/// provider that could not be reached or did not answer in time (an <see cref="AiServiceException"/> wrapping a
/// connection failure, an I/O error or the client's timeout, as the OpenAI-compatible provider raises them), a
/// <see cref="TimeoutException"/>, a cancellation the caller did not ask for (a client's own deadline), and a database
/// failure the driver calls transient or a serialization conflict. Anything else (configuration, access, a refused or
/// unreadable request, a deleted query) is not. Decided by the exception's type, status and driver code, never its
/// message. Not the request queue's retry rule, which knows only the provider's own transient failures.
/// </summary>
internal static class AiTransientFailures
{
    public static bool IsTransient(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        return exception switch
        {
            LlmTransientException or LlmQueueSaturatedException or LlmProviderRetiredException => true,
            TimeoutException or OperationCanceledException => true,
            HttpRequestException http => IsTransientStatus(http),
            AiServiceException { InnerException: { } inner } => IsUnreachableOrTimedOut(inner),
            _ => IsDatabaseTransient(exception)
        };
    }

    private static bool IsTransientStatus(HttpRequestException exception)
    {
        return exception.StatusCode is null
            || (int)exception.StatusCode.Value is 408 or 429 or (>= 500 and <= 599);
    }

    // What a provider wraps when the service could not be reached (a connection failure without a status, an I/O error)
    // or did not answer in time (the client's timeout).
    private static bool IsUnreachableOrTimedOut(Exception inner)
    {
        return inner is HttpRequestException { StatusCode: null }
            or IOException
            or TimeoutException
            or OperationCanceledException;
    }

    private static bool IsDatabaseTransient(Exception exception)
    {
        if (DbSerializationConflict.IsSerializationConflict(exception))
        {
            return true;
        }

        for (var current = exception; current != null; current = current.InnerException)
        {
            if (current is DbException { IsTransient: true })
            {
                return true;
            }
        }

        return false;
    }
}
