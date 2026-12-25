using System.Runtime.CompilerServices;

namespace Beacon.AI.Services.LlmProviders;

internal static class LlmStreams
{
    /// <summary>
    /// The provider's stream, opened by its first read. A provider need not be an async iterator: one that throws straight
    /// from <see cref="ILlmProvider.StreamAsync"/> then fails that read, where the reader handles failures.
    /// </summary>
    public static async IAsyncEnumerable<LlmStreamUpdate> OpenOnFirstReadAsync(
        ILlmProvider provider,
        LlmRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var update in provider.StreamAsync(request, cancellationToken))
        {
            yield return update;
        }
    }
}
