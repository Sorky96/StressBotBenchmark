using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Spectre.Console;

namespace StressBotBenchmark
{
    class Program
    {
        static async Task Main(string[] args)
        {
            Console.WriteLine("========================================");
            Console.WriteLine("    StressBotBenchmark (C# Rewrite)");
            Console.WriteLine("========================================");

            BotConfig config;
            try
            {
                var (configPath, botCount) = ParseArgs(args);
                config = BotConfig.Load(configPath);
                if (botCount.HasValue)
                    config.BotCount = botCount.Value;
            }
            catch (Exception ex) when (ex is ArgumentException or FileNotFoundException or InvalidDataException)
            {
                Console.Error.WriteLine($"[Error] {ex.Message}");
                Console.Error.WriteLine("Usage: StressBotBenchmark [botCount] [--bots N] [--config|-c path]");
                Environment.ExitCode = 2;
                return;
            }

            Console.WriteLine(config.UseApiLogin
                ? $"HTTP API login: enabled ({config.ApiLoginUrl})"
                : "HTTP API login: disabled (set UseApiLogin=true in config.json if your server requires it)");

            using var stop = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
            var runner = new BenchmarkRunner(config);
            try
            {
                var run = runner.RunAsync(stop.Token);
                var dashboard = DashboardLoopAsync(config, runner, stop.Token);
                await Task.WhenAny(run, dashboard);
                stop.Cancel();
                await Task.WhenAll(run, dashboard);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }

        static (string? ConfigPath, int? BotCount) ParseArgs(string[] args)
        {
            string? configPath = null;
            int? botCount = null;
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (arg == "--config" || arg == "-c")
                {
                    if (i + 1 >= args.Length) throw new ArgumentException($"Missing value for '{arg}'.");
                    configPath = args[++i];
                }
                else if (arg.StartsWith("--config="))
                {
                    configPath = arg["--config=".Length..];
                }
                else if (arg == "--bots")
                {
                    if (i + 1 >= args.Length) throw new ArgumentException("Missing value for '--bots'.");
                    botCount = ParseBotCount(args[++i]);
                }
                else if (arg.StartsWith("--bots="))
                {
                    botCount = ParseBotCount(arg["--bots=".Length..]);
                }
                else if (!arg.StartsWith("-") && botCount == null)
                {
                    botCount = ParseBotCount(arg);
                }
                else
                {
                    throw new ArgumentException($"Unknown argument '{arg}'.");
                }
            }
            return (configPath, botCount);
        }

        static int ParseBotCount(string value)
        {
            if (!int.TryParse(value, out int count) || count < 1)
                throw new ArgumentException($"Invalid bot count '{value}', expected a positive integer.");
            return count;
        }

        static async Task DashboardLoopAsync(BotConfig config, BenchmarkRunner runner, CancellationToken token)
        {
            using var sampler = new MetricsSampler(runner);
            await AnsiConsole.Live(new Panel("Initializing...")).StartAsync(async ctx =>
            {
                while (!token.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(1, config.DashboardIntervalMs)), token);
                    var s = sampler.Sample();
                    var table = new Table().Border(TableBorder.Rounded).Expand();
                    table.AddColumn("Metric");
                    table.AddColumn("Value");
                    table.AddColumn("Totals");
                    table.AddRow("Status", $"In-world: {s.InWorld}/{s.Target} | TCP: {s.Connected}", $"Launched: {s.Launched} | Disc: {s.Disconnects} | Reconn: {s.Reconnects}");
                    table.AddRow("Network", $"In: {s.BytesInPerSecond / 1024:F1} KiB/s | Out: {s.BytesOutPerSecond / 1024:F1} KiB/s", $"Packets: {s.PacketsIn} in / {s.PacketsOut} out");
                    table.AddRow("Packets", $"{s.PacketsPerBot:F2} incoming/s/bot", $"Atk: {s.Attacks} | Walk: {s.Walks} | Spell: {s.Spells}");
                    table.AddRow("Engagement", $"Attacking: {s.ActiveAttackers}", $"Taking damage: {s.TakingDamage}");
                    table.AddRow("Telemetry", $"Avg drain: {s.AverageDrainMs:F2} ms | Max: {s.MaxDrainMs:F2} ms", $"CPU: {s.CpuPercent:F1}% ({s.CpuCores:F1} cores) | RAM: {s.PrivateMemoryMb:F1} MiB");
                    table.AddRow("Response (5 s)", s.Response is { Samples: > 0 } r ? $"p50: {r.P50Ms:F0} ms | p99: {r.P99Ms:F0} ms | Max: {r.MaxMs:F0} ms" : "No replies", $"Unanswered: {s.ProbeTimeouts} | Longest wait now: {s.LongestWaitMs:F0} ms");
                    table.AddRow("Tracking", $"Monster observations (sum per bot): {s.MonsterObservations}", $"Elapsed: {s.Elapsed:g}");
                    if (s.Warning is not null) table.AddRow("[yellow]Warning[/]", $"[yellow]{Markup.Escape(s.Warning)}[/]", "");
                    ctx.UpdateTarget(new Panel(table).Header("Tibia 10.98 StressBot Cluster").Border(BoxBorder.Double));
                }
            });
        }
    }
}
