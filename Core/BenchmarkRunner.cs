namespace StressBotBenchmark;

public sealed class BenchmarkRunner
{
    private readonly BotConfig _config;
    private readonly System.Collections.Concurrent.ConcurrentQueue<TibiaBot> _bots = new();
    public BotMetrics Metrics { get; } = new();
    public TibiaBot[] GetBotsSnapshot() => _bots.ToArray();
    public BenchmarkRunner(BotConfig config) => _config = config;

    public async Task RunAsync(CancellationToken token)
    {
        var tasks = new List<Task>();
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
            await Task.WhenAll(tasks);
        }
        finally
        {
            foreach (var bot in _bots) bot.Stop();
            await Task.WhenAll(tasks);
        }
    }
}
