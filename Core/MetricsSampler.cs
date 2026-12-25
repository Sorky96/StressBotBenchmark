using System.Diagnostics;

namespace StressBotBenchmark;

public sealed record BenchmarkSnapshot(
    TimeSpan Elapsed, int Target, int Launched, int Connected, int InWorld,
    long BytesIn, long BytesOut, long PacketsIn, long PacketsOut,
    double BytesInPerSecond, double BytesOutPerSecond, double PacketsInPerSecond,
    double PacketsOutPerSecond, int Walks, int Spells, int Attacks, int Chats,
    int Disconnects, int Reconnects, int ActiveAttackers, int TakingDamage,
    long MonsterObservations, double AverageDrainMs, double MaxDrainMs,
    double CpuPercent, double PrivateMemoryMb,
    double CpuCores = 0, LatencySnapshot? Response = null, LatencySnapshot? ResponseSession = null,
    int ProbeTimeouts = 0, double LongestWaitMs = 0, string? Warning = null)
{
    public double PacketsPerBot => InWorld == 0 ? 0 : PacketsInPerSecond / InWorld;
}

public sealed class MetricsSampler : IDisposable
{
    private readonly BenchmarkRunner _runner;
    private readonly Process _process = Process.GetCurrentProcess();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private TimeSpan _previousTime, _previousCpu;
    private long _in, _out;
    private long _packetsIn, _packetsOut;
    private readonly object _gate = new();

    public MetricsSampler(BenchmarkRunner runner)
    {
        _runner = runner;
        _previousCpu = _process.TotalProcessorTime;
        _in = runner.Metrics.BytesIn;
        _out = runner.Metrics.BytesOut;
        _packetsIn = runner.Metrics.PacketsIn;
        _packetsOut = runner.Metrics.Sent;
    }

    public BenchmarkSnapshot Sample()
    {
        lock (_gate)
        {
            var now = _clock.Elapsed;
            var seconds = Math.Max((now - _previousTime).TotalSeconds, 0.001);
            var m = _runner.Metrics;
            var bytesIn = m.BytesIn;
            var bytesOut = m.BytesOut;
            var packetsIn = m.PacketsIn;
            var packetsOut = m.Sent;
            _process.Refresh();
            var cpu = _process.TotalProcessorTime;
            var bots = _runner.GetBotsSnapshot();
            var threshold = DateTime.UtcNow.AddSeconds(-2);
            int world = 0, attackers = 0, damage = 0;
            long monsters = 0;
            long timestamp = Stopwatch.GetTimestamp();
            double longestWait = 0;
            foreach (var bot in bots)
            {
                monsters += bot.TrackedMonstersTotal;
                if (!bot.InWorld) continue;
                world++;
                longestWait = Math.Max(longestWait, bot.PendingProbeMs(timestamp));
                if (bot.LastAttackTime > threshold) attackers++;
                if (bot.LastDamageTakenTime > threshold) damage++;
            }
            double cores = Math.Max(0, (cpu - _previousCpu).TotalSeconds / seconds);
            double cpuPercent = Math.Clamp(cores / Environment.ProcessorCount * 100, 0, 100);
            var result = new BenchmarkSnapshot(now, _runner.Target, bots.Length, m.ConnectedCount, world,
                bytesIn, bytesOut, packetsIn, packetsOut,
                (bytesIn - _in) / seconds, (bytesOut - _out) / seconds,
                (packetsIn - _packetsIn) / seconds, (packetsOut - _packetsOut) / seconds,
                m.Walks, m.Spells, m.Attacks, m.Chats, m.Disconnects, m.Reconnects,
                attackers, damage, monsters, m.AvgDrainMs, m.MaxSendLagMs,
                cpuPercent, _process.PrivateMemorySize64 / 1048576.0,
                cores, m.Response.LastWindow(timestamp), m.Response.Session(), m.ProbeTimeouts, longestWait,
                LoadWarning.For(_runner.Host, cpuPercent, cores, m.TimerLateness.LastWindow(timestamp).P99Ms));
            _previousTime = now; _previousCpu = cpu;
            _in = bytesIn; _out = bytesOut; _packetsIn = packetsIn; _packetsOut = packetsOut;
            return result;
        }
    }

    public void Dispose() { lock (_gate) _process.Dispose(); }
}
