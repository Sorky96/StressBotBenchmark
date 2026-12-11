using Xunit;
using System.Net.Sockets;
using System.Text.Json;
namespace StressBotBenchmark.Tests;
public class CoreTests
{
    [Fact]
    public void DiagnosticsAggregateConcurrentFailures()
    {
        var diagnostics = new BenchmarkDiagnostics();
        Parallel.For(0, 1000, _ => diagnostics.Record(new SocketException((int)SocketError.ConnectionRefused)));
        var entry = Assert.Single(diagnostics.Snapshot());
        Assert.Equal(1000L, entry.Count);
        Assert.Contains("ConnectionRefused", entry.Reason);
    }
    [Fact]
    public void EmptySamplerHasFiniteRates()
    {
        var runner = new BenchmarkRunner(new BotConfig { BotCount = 1 });
        using var sampler = new MetricsSampler(runner);
        var s = sampler.Sample();
        Assert.Equal(0, s.Connected);
        Assert.Equal(0d, s.PacketsPerBot);
        Assert.True(double.IsFinite(s.CpuPercent));
        Assert.Equal(0d, s.PacketsInPerSecond);
    }
    [Fact]
    public void HistoryRoundTripAndCsvEscape()
    {
        var config = new BotConfig { Host = "=example", Password = "secret-test-value", BotCount = 1 };
        using var sampler = new MetricsSampler(new BenchmarkRunner(config));
        var accumulator = new SessionAccumulator(config);
        var sample = sampler.Sample() with { InWorld = 1, PacketsIn = 3000000000L, CpuPercent = 20 };
        accumulator.Observe(sample);
        accumulator.Observe(sample with { InWorld = 0, CpuPercent = 90 }, true);
        var record = accumulator.Finish("Stopped", []);
        Assert.Equal(1, record.PeakBots);
        Assert.Equal(20d, record.PeakCpu);
        var json = SessionHistory.ToJson(record);
        Assert.DoesNotContain(config.Password, json);
        Assert.Equal(3000000000L, JsonSerializer.Deserialize<SessionRecord>(json)!.Final.PacketsIn);
        Assert.Contains("'=example", SessionHistory.ToCsv([record]));
    }
}
