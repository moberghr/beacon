namespace Beacon.Core.Exceptions;

/// <summary>
/// The LLM provider a request was handed to was replaced by a new configuration before it sent the request, and sends
/// nothing any more. The request queue does not retry it (another attempt would reach the same retired provider);
/// <c>DelegatingLlmProvider</c> hands the request once to the provider that is active now.
/// </summary>
public sealed class LlmProviderRetiredException : AiServiceException
{
    public LlmProviderRetiredException(string message)
        : base(message)
    {
    }
}
