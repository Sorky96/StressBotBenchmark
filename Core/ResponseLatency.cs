using System.Diagnostics;

namespace StressBotBenchmark;

public sealed record LatencySnapshot(long Samples, double P50Ms, double P99Ms, double MaxMs)
{
    public static readonly LatencySnapshot Empty = new(0, 0, 0, 0);
}

/// <summary>Fixed-size histogram with 2% wide buckets, so long sessions do not grow in memory.</summary>
public sealed class LatencyHistogram
{
    private const double FloorMs = 0.01;
    private static readonly double LogGrowth = Math.Log(1.02);
    private readonly long[] _buckets = new long[1200];
    private long _count;
    private double _max;

    public void Add(double ms)
    {
        int index = ms <= FloorMs ? 0 : (int)Math.Ceiling(Math.Log(ms / FloorMs) / LogGrowth);
        _buckets[Math.Min(index, _buckets.Length - 1)]++;
        _count++;
        _max = Math.Max(_max, ms);
    }

    public void Clear()
    {
        Array.Clear(_buckets);
        _count = 0;
        _max = 0;
    }

    public LatencySnapshot Snapshot() =>
        _count == 0 ? LatencySnapshot.Empty : new(_count, Percentile(0.50), Percentile(0.99), _max);

    private double Percentile(double quantile)
    {
        long rank = (long)Math.Ceiling(quantile * _count), seen = 0;
        for (int i = 0; i < _buckets.Length; i++)
        {
            seen += _buckets[i];
            if (seen >= rank) return Math.Min(_max, FloorMs * Math.Exp(LogGrowth * (i - 0.5)));
        }
        return _max;
    }
}

/// <summary>Collects samples into fixed windows plus a whole-session total.</summary>
public sealed class LatencyTracker
{
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(5);
    private static readonly long WindowTicks = (long)(Window.TotalSeconds * Stopwatch.Frequency);
    private readonly object _gate = new();
    private readonly LatencyHistogram _current = new(), _session = new();
    private LatencySnapshot _last = LatencySnapshot.Empty;
    private long _windowStart;

    public LatencyTracker(long? start = null) => _windowStart = start ?? Stopwatch.GetTimestamp();

    public void Record(double ms, long now)
    {
        lock (_gate)
        {
            Roll(now);
            _current.Add(ms);
            _session.Add(ms);
        }
    }

    /// <summary>The last completed window. Empty when nothing was recorded in it.</summary>
    public LatencySnapshot LastWindow(long now)
    {
        lock (_gate) { Roll(now); return _last; }
    }

    public LatencySnapshot Session()
    {
        lock (_gate) return _session.Snapshot();
    }

    private void Roll(long now)
    {
        long periods = (now - _windowStart) / WindowTicks;
        if (periods <= 0) return;
        _last = periods == 1 ? _current.Snapshot() : LatencySnapshot.Empty;
        _current.Clear();
        _windowStart += periods * WindowTicks;
    }
}

/// <summary>
/// Times one bot's own turn until the server reports it back.
/// </summary>
public sealed class TurnProbe
{
    private readonly object _gate = new();
    private int _direction = -1;
    private int _previous = -1;
    private long _sentAt;

    /// <summary>
    /// Returns two different directions to send in order; the second one is timed.
    /// The server ignores a turn to the direction already faced, so the first guarantees the second is a real turn.
    /// </summary>
    public (int First, int Second) Begin(Random random, long now)
    {
        lock (_gate)
        {
            // Never reuse the last direction: a late reply to it would be taken for this one.
            int second;
            do second = random.Next(4); while (second == _previous);
            int first = (second + random.Next(1, 4)) % 4;
            _direction = _previous = second;
            _sentAt = now;
            return (first, second);
        }
    }

    public bool TryComplete(int direction, long now, out double ms)
    {
        lock (_gate)
        {
            ms = 0;
            if (_direction < 0 || direction != _direction) return false;
            ms = Stopwatch.GetElapsedTime(_sentAt, now).TotalMilliseconds;
            _direction = -1;
            return true;
        }
    }

    public double PendingMs(long now)
    {
        lock (_gate) return _direction < 0 ? 0 : Math.Max(0, Stopwatch.GetElapsedTime(_sentAt, now).TotalMilliseconds);
    }

    public void Cancel()
    {
        lock (_gate) _direction = -1;
    }
}
