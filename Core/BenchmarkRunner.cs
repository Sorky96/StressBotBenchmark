using System.Diagnostics;

namespace StressBotBenchmark;

public sealed class BenchmarkRunner
{
    private readonly BotConfig _config;
    private readonly System.Collections.Concurrent.ConcurrentQueue<TibiaBot> _bots = new();
    private int _started;
    public int Target => _config.BotCount;
    public string Host => _config.Host;
    public BotMetrics Metrics { get; } = new();
    public TibiaBot[] GetBotsSnapshot() => _bots.ToArray();
    public BenchmarkRunner(BotConfig config) => _config = config;

    public async Task RunAsync(CancellationToken token)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0) throw new InvalidOperationException("Runner is single-use.");
        using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
        token = session.Token;
        var tasks = new List<Task> { MeasureTimerLatenessAsync(token) };
        try
        {
            for (int i = 1; i <= _config.BotCount; i++)
            {
                token.ThrowIfCancellationRequested();
                var bot = new TibiaBot($"{_config.Prefix}_{i.ToString($"D{_config.AccountWidth}")}", _config.Password, _config, Metrics);
                _bots.Enqueue(bot);
                tasks.Add(bot.StartAsync(token));
                if (_config.LoginDelayMs > 0)
                    await Task.Delay(TimeSpan.FromMilliseconds(_config.LoginDelayMs), token);
                if (_config.BurstSize > 0 && i % _config.BurstSize == 0 && _config.BurstPauseMs > 0)
                    await Task.Delay(TimeSpan.FromMilliseconds(_config.BurstPauseMs), token);
            }
            await Task.WhenAll(tasks.Skip(1));
        }
        finally
        {
            session.Cancel();
            await Task.WhenAll(tasks);
        }
    }

    // Runs on the same thread pool as the bots, so it is late whenever they are.
    private async Task MeasureTimerLatenessAsync(CancellationToken token)
    {
        const int intervalMs = 100;
        try
        {
            while (true)
            {
                long start = Stopwatch.GetTimestamp();
                await Task.Delay(intervalMs, token);
                long now = Stopwatch.GetTimestamp();
                Metrics.TimerLateness.Record(Math.Max(0, Stopwatch.GetElapsedTime(start, now).TotalMilliseconds - intervalMs), now);
            }
        }
        catch (OperationCanceledException) { }
    }
}
