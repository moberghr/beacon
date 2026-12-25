namespace Beacon.Core.Exceptions;

/// <summary>
/// A request that uses tools was refused because the active provider or model takes none. It was not sent. Ask
/// <c>ILlmProvider.SupportsTools</c> first.
/// </summary>
public sealed class LlmToolsNotSupportedException : AiServiceException
{
    public LlmToolsNotSupportedException()
        : base("The configured LLM provider or model does not support tool calling.")
    {
    }
}
