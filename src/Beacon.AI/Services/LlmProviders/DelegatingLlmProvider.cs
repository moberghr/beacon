using System.Runtime.CompilerServices;
using Beacon.AI.Models.Configuration;
using Beacon.Core.Exceptions;
using Beacon.Core.Helpers;
using Beacon.Core.Models.Ai;
using Microsoft.Extensions.Logging;

namespace Beacon.AI.Services.LlmProviders;

/// <summary>
/// A proxy <see cref="ILlmProvider"/> that delegates to the current provider in
/// <see cref="LlmProviderManager"/>, ensuring all consumers see the latest provider after a
/// hot-swap. All completion calls are funnelled through <see cref="LlmRequestQueue"/> so the
/// configured <c>MaxConcurrentRequests</c> limit and retry policy apply uniformly — callers
/// must NOT inject concrete providers and never need to depend on the queue directly.
/// </summary>
public class DelegatingLlmProvider : ILlmProvider
{
    private readonly LlmProviderManager _manager;
    private readonly LlmRequestQueue _queue;
    private readonly ILogger<DelegatingLlmProvider>? _logger;

    public DelegatingLlmProvider(LlmProviderManager manager, LlmRequestQueue queue)
        : this(manager, queue, null)
    {
    }

    public DelegatingLlmProvider(LlmProviderManager manager, LlmRequestQueue queue, ILogger<DelegatingLlmProvider>? logger)
    {
        _logger = logger;
        _manager = manager ?? throw new ArgumentNullException(nameof(manager));
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
    }

    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // One span per completion, around the queue so it covers the wait for a slot and the retries too.
        return await RouteAsync(
            request,
            (provider, configuration, model) => LlmCompletionTelemetry.TraceAsync(
                ProviderKind(configuration),
                model,
                request,
                () => _queue.EnqueueRequestAsync(provider, request, cancellationToken)),
            cancellationToken);
    }

    /// <summary>
    /// Streams from the provider that is active now. The fallbacks of <see cref="CompleteAsync"/> (fast tier to the main
    /// model, a replaced provider to the new one) apply until the first update arrives; from then on the stream stays with
    /// the provider that sent it, and its failure reaches the caller.
    /// </summary>
    public async IAsyncEnumerable<LlmStreamUpdate> StreamAsync(
        LlmRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using var updates = await RouteAsync(
            request,
            (provider, configuration, model) => OpenAsync(
                LlmCompletionTelemetry.TraceStreamAsync(
                    ProviderKind(configuration),
                    model,
                    request,
                    _queue.EnqueueStreamAsync(provider, request, cancellationToken),
                    cancellationToken),
                cancellationToken),
            cancellationToken);
        do
        {
            yield return updates.Current;
        }
        while (await updates.MoveNextAsync());
    }

    /// <summary>
    /// Whether a request of this tier can use tools now: a fast-tier one also when only the main model takes them, which
    /// then serves it. False while no provider is configured.
    /// </summary>
    public bool SupportsTools(LlmTier tier = LlmTier.Default)
    {
        var (main, fast, _) = _manager.ActiveSnapshot();

        return main?.SupportsTools(tier) == true
            || (main is not null && tier == LlmTier.Fast && fast?.SupportsTools(LlmTier.Fast) == true);
    }

    public Task<TokenCount> CountTokensAsync(string text, CancellationToken cancellationToken = default)
    {
        var provider = RequireProvider();
        return provider.CountTokensAsync(text, cancellationToken);
    }

    // Sends the request to the provider that serves it: send takes the provider, its configuration and the model's name.
    private async Task<T> RouteAsync<T>(
        LlmRequest request,
        Func<ILlmProvider, LlmConfiguration, string?, Task<T>> send,
        CancellationToken cancellationToken)
    {
        // One snapshot per call: a fast provider is never paired with a main provider or configuration from another one,
        // so a concurrent hot-swap never tags a call with another provider's kind or model.
        var (main, fast, configuration) = _manager.ActiveSnapshot();
        main ??= RequireProvider();

        // A fast model that takes no tools is passed over for a request that uses them.
        if (request.Tier == LlmTier.Fast && fast is not null && Takes(fast, request))
        {
            try
            {
                return await SendToFastAsync(fast, configuration, request, send);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && cancellationToken.IsCancellationRequested)
                && MainTakes(request))
            {
                // The failure's types and codes only: an SDK message can carry credential or model details.
                _logger?.LogWarning(
                    "Fast-tier LLM call failed ({Failure}). Serving the request on the main provider.",
                    FailureCodes.Describe(ex));
            }

            // The configuration may have changed while the fast call ran: the fallback goes to the provider that is
            // active now, never to the one captured before it (which could hold retired credentials).
            var current = _manager.ActiveSnapshot();
            var currentMain = current.Main ?? throw NotConfigured();

            return await SendToMainAsync(currentMain, current.Configuration, send);
        }

        return await SendToMainAsync(main, configuration, send);
    }

    private static bool Takes(ILlmProvider provider, LlmRequest request)
    {
        return !request.UsesTools || provider.SupportsTools(request.Tier);
    }

    // Without tools on the main model the fast model's own failure reaches the caller, not a refusal of the fallback.
    private bool MainTakes(LlmRequest request)
    {
        return _manager.ActiveSnapshot().Main is not { } main || Takes(main, request);
    }

    // A main provider replaced while the request waited for a slot or a retry refuses it unsent: the request goes once to
    // the provider that is active now.
    private async Task<T> SendToMainAsync<T>(
        ILlmProvider main,
        LlmConfiguration configuration,
        Func<ILlmProvider, LlmConfiguration, string?, Task<T>> send)
    {
        try
        {
            return await SendAsync(main, configuration, configuration.Model, send);
        }
        catch (LlmProviderRetiredException)
        {
            var current = _manager.ActiveSnapshot();
            var currentMain = current.Main ?? throw NotConfigured();
            if (ReferenceEquals(currentMain, main))
            {
                throw;
            }

            _logger?.LogInformation("The LLM provider was replaced while a request waited; the request goes to the new one.");

            return await SendAsync(currentMain, current.Configuration, current.Configuration.Model, send);
        }
    }

    // The same for a fast provider. Without another one that takes the request, its refusal is a failure as any other.
    private async Task<T> SendToFastAsync<T>(
        ILlmProvider fast,
        LlmConfiguration configuration,
        LlmRequest request,
        Func<ILlmProvider, LlmConfiguration, string?, Task<T>> send)
    {
        try
        {
            return await SendAsync(fast, configuration, configuration.FastModel, send);
        }
        catch (LlmProviderRetiredException)
        {
            var (_, currentFast, currentConfiguration) = _manager.ActiveSnapshot();
            if (currentFast is null || ReferenceEquals(currentFast, fast) || !Takes(currentFast, request))
            {
                throw;
            }

            _logger?.LogInformation("The fast LLM provider was replaced while a request waited; the request goes to the new one.");

            return await SendAsync(currentFast, currentConfiguration, currentConfiguration.FastModel, send);
        }
    }

    private Task<T> SendAsync<T>(
        ILlmProvider provider,
        LlmConfiguration configuration,
        string? model,
        Func<ILlmProvider, LlmConfiguration, string?, Task<T>> send)
    {
        // Recursion guard: pass the INNER provider to the queue, never `this`. If `this` were
        // passed, the queue would call back into DelegatingLlmProvider.CompleteAsync, which
        // would re-enqueue forever.
        if (ReferenceEquals(provider, this))
        {
            throw new InvalidOperationException(
                "LlmProviderManager.CurrentProvider must not be the DelegatingLlmProvider itself.");
        }

        return send(provider, configuration, model);
    }

    // Reads the stream's first update, so that a failure before any text can still fall back to another provider.
    private static async Task<IAsyncEnumerator<LlmStreamUpdate>> OpenAsync(
        IAsyncEnumerable<LlmStreamUpdate> stream,
        CancellationToken cancellationToken)
    {
        var updates = stream.GetAsyncEnumerator(cancellationToken);
        try
        {
            if (!await updates.MoveNextAsync())
            {
                throw new InvalidOperationException("The request queue ended a stream without an update.");
            }

            return updates;
        }
        catch
        {
            await updates.DisposeAsync();
            throw;
        }
    }

    private static string ProviderKind(LlmConfiguration configuration)
    {
        return configuration.Provider.ToString().ToLowerInvariant();
    }

    // When the configured provider is not installed, the manager's install message says what to do; otherwise the
    // provider is not configured (no key yet) or could not be built.
    private ILlmProvider RequireProvider()
    {
        return _manager.CurrentProvider ?? throw NotConfigured();
    }

    private InvalidOperationException NotConfigured()
    {
        return new InvalidOperationException(
            _manager.InactiveReason ?? "LLM provider is not configured. Configure it via Admin Settings.");
    }
}
