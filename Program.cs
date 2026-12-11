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
            var metrics = runner.Metrics;
            long lastBytesIn = 0;
            long lastBytesOut = 0;
            int lastPacketsIn = 0;

            using var proc = System.Diagnostics.Process.GetCurrentProcess();
            TimeSpan lastCpuTime = proc.TotalProcessorTime;
            DateTime lastTime = DateTime.UtcNow;

            await AnsiConsole.Live(new Panel("Initializing..."))
                .StartAsync(async ctx =>
                {
                    while (!token.IsCancellationRequested)
                    {
                        await Task.Delay((int)config.DashboardIntervalMs, token);
                        var bots = runner.GetBotsSnapshot().ToList();
                        
                        long bytesInNow = metrics.BytesIn;
                        long bytesOutNow = metrics.BytesOut;
                        int packetsInNow = metrics.PacketsIn;

                        long bytesInSec = bytesInNow - lastBytesIn;
                        long bytesOutSec = bytesOutNow - lastBytesOut;
                        int packetsInSec = packetsInNow - lastPacketsIn;

                        lastBytesIn = bytesInNow;
                        lastBytesOut = bytesOutNow;
                        lastPacketsIn = packetsInNow;

                        proc.Refresh();

                        TimeSpan cpuTime = proc.TotalProcessorTime;
                        DateTime now = DateTime.UtcNow;
                        double elapsed = Math.Max((now - lastTime).TotalSeconds, 0.001);
                        double cpuUsage = (cpuTime - lastCpuTime).TotalMilliseconds / (now - lastTime).TotalMilliseconds / Environment.ProcessorCount * 100.0;
                        lastCpuTime = cpuTime;
                        lastTime = now;
                        double ramMb = proc.PrivateMemorySize64 / 1024.0 / 1024.0;

                        int inWorldCount = bots.FindAll(b => b.InWorld).Count;
                        int target = config.BotCount;
                        string statusColor = inWorldCount >= target ? "green" : (inWorldCount > 0 ? "yellow" : "red");

                        int trackedMonstersTotal = bots.Sum(b => b.TrackedMonstersTotal);

                        double actionsPerBot = inWorldCount > 0 ? ((double)packetsInSec / elapsed / inWorldCount) : 0.0;

                        DateTime activeThreshold = DateTime.UtcNow.AddSeconds(-2);
                        int activeAttackers = bots.Count(b => b.LastAttackTime > activeThreshold);
                        int takingDamage = bots.Count(b => b.LastDamageTakenTime > activeThreshold);
                        double pctAttacking = inWorldCount > 0 ? (activeAttackers * 100.0 / inWorldCount) : 0.0;
                        double pctDamage = inWorldCount > 0 ? (takingDamage * 100.0 / inWorldCount) : 0.0;

                        var table = new Table().Border(TableBorder.Rounded).Expand();
                        table.AddColumn(new TableColumn("[bold teal]Metric[/]").Centered());
                        table.AddColumn(new TableColumn("[bold teal]Value[/]").Centered());
                        table.AddColumn(new TableColumn("[bold teal]Global Totals[/]").Centered());

                        table.AddRow(
                            "Status", 
                            $"[{statusColor}]In-World: {inWorldCount} / {target}[/]", 
                            $"[{statusColor}]Disc: {metrics.Disconnects} | Reconn: {metrics.Reconnects}[/]"
                        );
                        table.AddRow(
                            "Network", 
                            $"[blue]In:[/] {bytesInSec / elapsed / 1024.0:F1} KB/s | [fuchsia]Out:[/] {bytesOutSec / elapsed / 1024.0:F1} KB/s", 
                            $"Pkt In: [blue]{metrics.PacketsIn}[/] | Out: [fuchsia]{metrics.Sent}[/]"
                        );
                        table.AddRow(
                            "Incoming packets (/sec)", 
                            $"[orange3]Packets/s/Bot:[/] {actionsPerBot:F2}", 
                            $"Atk: {metrics.Attacks} | Wlk: {metrics.Walks} | Mgc: {metrics.Spells}"
                        );
                        table.AddRow(
                            "Engagement",
                            $"[maroon]Attacking:[/] {pctAttacking:F1}% ({activeAttackers})",
                            $"[red]Taking Dmg:[/] {pctDamage:F1}% ({takingDamage})"
                        );
                        table.AddRow(
                            "Telemetry",
                            $"[fuchsia]Avg Drain:[/] {metrics.AvgDrainMs:F2}ms | [fuchsia]Max Lag:[/] {metrics.MaxSendLagMs:F2}ms",
                            $"[silver]CPU:[/] {cpuUsage:F1}% | [silver]RAM:[/] {ramMb:F1} MB"
                        );
                        table.AddRow(
                            "Tracking",
                            $"[green]Monsters Seen:[/] {trackedMonstersTotal} (sum per bot)",
                            $"Queue wait: not measured"
                        );

                        var panel = new Panel(table)
                            .Header("[bold yellow]Tibia 10.98 StressBot Cluster[/]")
                            .Border(BoxBorder.Double);

                        ctx.UpdateTarget(panel);
                    }
                });
        }
    }
}
