namespace Beacon.MCP.Services;

/// <summary>
/// The cap on what refused MCP requests can write to the security audit trail (<c>auth.mcp_request_refused</c>). A client
/// with the wrong credential repeats its requests, and a caller that is not signed in can repeat them freely, so in each
/// <see cref="WindowMinutes"/>-minute window in this process one caller leaves at most one event per reason and method
/// code (the methods are a fixed list, and every caller that is not signed in counts as one caller), and at most
/// <see cref="MaxEventsPerWindow"/> events are recorded at all. A refusal over the cap is still refused
/// and logged, only not recorded. The keys are held in memory for the window and never written anywhere.
/// </summary>
internal sealed class McpScopeRefusalAuditLimiter
{
    public const int WindowMinutes = 10;

    public const int MaxEventsPerWindow = 120;

    private const long WindowMilliseconds = WindowMinutes * 60_000L;

    private readonly Func<long> _clock;
    private readonly HashSet<(string Caller, string Reason, string Method)> _recorded = [];
    private readonly object _sync = new();
    private long _windowStart;

    public McpScopeRefusalAuditLimiter()
        : this(() => Environment.TickCount64)
    {
    }

    internal McpScopeRefusalAuditLimiter(Func<long> clock)
    {
        _clock = clock;
        _windowStart = clock();
    }

    /// <summary>Whether this refusal of <paramref name="caller"/>'s <paramref name="method"/> for <paramref name="reason"/> may be written to the audit trail.</summary>
    public bool TryAcquire(string caller, string reason, string method)
    {
        lock (_sync)
        {
            var now = _clock();
            if (now - _windowStart >= WindowMilliseconds)
            {
                _windowStart = now;
                _recorded.Clear();
            }

            if (_recorded.Count >= MaxEventsPerWindow)
            {
                return false;
            }

            return _recorded.Add((caller, reason, method));
        }
    }
}
