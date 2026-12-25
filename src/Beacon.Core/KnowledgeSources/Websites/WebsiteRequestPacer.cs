namespace Beacon.Core.KnowledgeSources.Websites;

/// <summary>
/// Keeps the requests to one host apart: each waits for its turn, however many sources of that host sync at once in this
/// process. Holds hosts and times only.
/// </summary>
internal sealed class WebsiteRequestPacer(TimeProvider timeProvider)
{
    private const int MaxHosts = 1_000;

    // Longer than any interval a host may set or a site may ask for.
    private static readonly TimeSpan KeptFor = TimeSpan.FromDays(1);

    private readonly Lock _lock = new();

    // When each host's last request was, or will be, sent.
    private readonly Dictionary<string, DateTimeOffset> _last = new(StringComparer.OrdinalIgnoreCase);

    public async Task WaitAsync(string host, TimeSpan interval, CancellationToken cancellationToken)
    {
        TimeSpan wait;
        DateTimeOffset turn;
        DateTimeOffset? before;
        lock (_lock)
        {
            var now = timeProvider.GetUtcNow();
            if (_last.Count >= MaxHosts)
            {
                var idle = _last
                    .Where(x => x.Value <= now - KeptFor)
                    .Select(x => x.Key)
                    .ToList();
                foreach (var name in idle)
                {
                    _last.Remove(name);
                }
            }

            before = _last.TryGetValue(host, out var last) ? last : null;
            turn = before + interval > now ? before.Value + interval : now;
            _last[host] = turn;
            wait = turn - now;
        }

        if (wait <= TimeSpan.Zero)
        {
            return;
        }

        try
        {
            await Task.Delay(wait, timeProvider, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Nothing was sent: the turn is given back, unless another request already waits behind it.
            lock (_lock)
            {
                if (before != null && _last.TryGetValue(host, out var last) && last == turn)
                {
                    _last[host] = before.Value;
                }
            }

            throw;
        }
    }
}
