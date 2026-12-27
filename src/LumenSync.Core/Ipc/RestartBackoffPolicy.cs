namespace LumenSync.Core.Ipc;

/// <summary>
/// Bounded exponential backoff tracker for crash-isolated worker supervision.
/// Resets immediately once a worker stays healthy for <see cref="HealthyResetSeconds"/>.
/// </summary>
public sealed class RestartBackoffPolicy
{
    private static readonly int[] DefaultDelaysMs = { 200, 500, 1200, 2500, 5000 };

    private readonly int[] _delaysMs;
    private readonly double _healthyResetSeconds;
    private int _consecutiveFailures;
    private int _totalRestarts;

    public RestartBackoffPolicy(int[]? delaysMs = null, double healthyResetSeconds = 30.0)
    {
        _delaysMs = delaysMs is { Length: > 0 } ? delaysMs : DefaultDelaysMs;
        _healthyResetSeconds = Math.Max(1.0, healthyResetSeconds);
    }

    public int ConsecutiveFailures => _consecutiveFailures;
    public int TotalRestarts => _totalRestarts;

    /// <summary>
    /// Records an unexpected worker exit given how long that worker ran, and returns the delay
    /// in milliseconds before spawning its replacement.
    /// </summary>
    public int RecordCrashAndGetDelayMs(double uptimeSeconds)
    {
        if (uptimeSeconds >= _healthyResetSeconds)
        {
            _consecutiveFailures = 0;
        }

        int idx = Math.Min(_consecutiveFailures, _delaysMs.Length - 1);
        int delay = _delaysMs[idx];
        _consecutiveFailures++;
        _totalRestarts++;
        return delay;
    }

    /// <summary>Returns true if the worker has crashed at least <paramref name="threshold"/> consecutive times without healthy uptime.</summary>
    public bool ShouldTriggerFallback(int threshold = 2) => _consecutiveFailures >= threshold;

    public void ResetConsecutiveFailures() => _consecutiveFailures = 0;
}
