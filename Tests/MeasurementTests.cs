using System.Buffers.Binary;
using System.Diagnostics;
using StressBotBenchmark.Network;
using Xunit;
namespace StressBotBenchmark.Tests;
public class MeasurementTests
{
    private static long Ms(double ms) => (long)(ms / 1000 * Stopwatch.Frequency);

    [Fact]
    public void MonsterScanMatchesByteByByteScan()
    {
        var random = new Random(1);
        for (int round = 0; round < 2000; round++)
        {
            var data = new byte[random.Next(0, 300)];
            random.NextBytes(data);
            for (int i = 0; i < data.Length; i += 5) data[i] = 0x40;
            var expected = new List<uint>();
            for (int i = 0; i <= data.Length - 4; i++)
            {
                uint value = BitConverter.ToUInt32(data, i);
                if (value is >= 0x40000000 and <= 0x401FFFFF) expected.Add(value);
            }
            var actual = new List<uint>();
            int offset = 0;
            while (PacketScanner.TryNextMonsterId(data, ref offset, out uint id)) actual.Add(id);
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public void FindsOwnIdAndOnlyOwnTurns()
    {
        byte[] login = [0x17, 0x17, 0x05, 0, 0, 0x10, 0x32, 0, 3, 9, 9];
        Assert.True(PacketScanner.TryGetOwnId(login, out uint id));
        Assert.Equal(0x10000005u, id);
        Assert.False(PacketScanner.TryGetOwnId(login.AsSpan(0, 8), out _));

        byte[] Turn(uint creature, byte direction)
        {
            byte[] m = [0x6B, 100, 0, 100, 0, 7, 1, 0x63, 0, 0, 0, 0, 0, direction, 0];
            BinaryPrimitives.WriteUInt32LittleEndian(m.AsSpan(9), creature);
            return m;
        }
        byte[] data = [.. Turn(0x10000006, 0), .. Turn(id, 1), .. Turn(id, 3)];
        int offset = 0;
        Assert.True(PacketScanner.TryNextTurn(data, id, ref offset, out int first));
        Assert.True(PacketScanner.TryNextTurn(data, id, ref offset, out int second));
        Assert.False(PacketScanner.TryNextTurn(data, id, ref offset, out _));
        Assert.Equal((1, 3), (first, second));
        offset = 0;
        Assert.False(PacketScanner.TryNextTurn(data.AsSpan(0, 28), id, ref offset, out _));
    }

    [Fact]
    public void ProbeTimesOnlyTheSecondTurnAndIgnoresLateReplies()
    {
        var probe = new TurnProbe();
        var random = new Random(1);
        int previous = -1;
        for (int i = 0; i < 200; i++)
        {
            var (first, second) = probe.Begin(random, Ms(1000));
            Assert.NotEqual(first, second);
            Assert.NotEqual(previous, second);
            Assert.False(probe.TryComplete(first, Ms(1010), out _));
            Assert.Equal(250, probe.PendingMs(Ms(1250)), 1.0);
            if (i % 2 == 0)
            {
                Assert.True(probe.TryComplete(second, Ms(1080), out double ms));
                Assert.Equal(80, ms, 1.0);
                Assert.Equal(0, probe.PendingMs(Ms(1250)));
            }
            else probe.Cancel();
            Assert.False(probe.TryComplete(second, Ms(1090), out _));
            previous = second;
        }
    }

    [Fact]
    public void PercentilesAreWithinTwoPercentAndWindowsExpire()
    {
        var tracker = new LatencyTracker(0);
        for (int i = 1; i <= 1000; i++) tracker.Record(i, Ms(i));
        Assert.Equal(0, tracker.LastWindow(Ms(4000)).Samples);
        var window = tracker.LastWindow(Ms(5100));
        Assert.Equal(1000, window.Samples);
        Assert.InRange(window.P50Ms, 490, 510);
        Assert.InRange(window.P99Ms, 970, 1000);
        Assert.Equal(1000, window.MaxMs);
        Assert.Equal(0, tracker.LastWindow(Ms(10100)).Samples);
        Assert.Equal(1000, tracker.Session().Samples);
    }

    [Theory]
    [InlineData("10.0.0.5", 24, 0, false)]
    [InlineData("10.0.0.5", 30, 0, false)]
    [InlineData("127.0.0.1", 30, 0, true)]
    [InlineData("localhost", 30, 0, true)]
    [InlineData("10.0.0.5", 85, 0, true)]
    [InlineData("10.0.0.5", 10, 60, true)]
    public void WarnsWhenTheBotsAreTheBottleneck(string host, double cpu, double late, bool warns) =>
        Assert.Equal(warns, LoadWarning.For(host, cpu, 3, late) is not null);

    private sealed class OneByteStream(byte[] data) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) =>
            base.ReadAsync(buffer[..Math.Min(1, buffer.Length)], token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadsAndDecryptsMessagesOfAnySizeInOrder(bool oneByteAtATime)
    {
        uint[] key = [1, 0x80000002, 3, 4];
        var random = new Random(1);
        var payloads = new[] { 1, 6, 7, 500, 4090, 9000, 40000, 65000, 3 }.Select(n => { var p = new byte[n]; random.NextBytes(p); return p; }).ToArray();
        var wire = new MemoryStream();
        foreach (var payload in payloads)
        {
            var data = new byte[(payload.Length + 2 + 7) / 8 * 8];
            BinaryPrimitives.WriteUInt16LittleEndian(data, (ushort)payload.Length);
            payload.CopyTo(data, 2);
            Xtea.Encrypt(data, key);
            var header = new byte[6];
            BinaryPrimitives.WriteUInt16LittleEndian(header, (ushort)(data.Length + 4));
            wire.Write(header);
            wire.Write(data);
        }
        var bytes = wire.ToArray();
        var reader = new MessageReader(oneByteAtATime ? new OneByteStream(bytes) : new MemoryStream(bytes));
        foreach (var expected in payloads)
        {
            var message = await reader.ReadAsync(default);
            AssertPayload(message.Span, expected);
        }
        await Assert.ThrowsAsync<EndOfStreamException>(async () => await reader.ReadAsync(default));
        Assert.False(MessageReader.TryDecrypt(new byte[4], key, out _));
        Assert.False(MessageReader.TryDecrypt(new byte[13], key, out _));

        void AssertPayload(Span<byte> message, byte[] expected)
        {
            Assert.True(MessageReader.TryDecrypt(message, key, out var payload));
            Assert.True(payload.SequenceEqual(expected));
        }
    }

    [Theory]
    [InlineData(new byte[] { 0x8C, 1, 0, 0, 0x40, 55 }, 1, CreatureSighting.Hurt)]
    [InlineData(new byte[] { 0x8C, 1, 0, 0, 0x40, 0 }, 1, CreatureSighting.Dead)]
    [InlineData(new byte[] { 0x8C, 1, 0, 0, 0x40 }, 1, CreatureSighting.None)]
    [InlineData(new byte[] { 0x62, 0, 1, 0, 0, 0x40 }, 2, CreatureSighting.Visible)]
    [InlineData(new byte[] { 0x61, 0, 0, 0, 0, 0, 1, 0, 0, 0x40 }, 6, CreatureSighting.Visible)]
    [InlineData(new byte[] { 1, 0, 0, 0x40, 9, 9 }, 0, CreatureSighting.None)]
    [InlineData(new byte[] { 7, 7, 1, 0, 0, 0x40 }, 2, CreatureSighting.None)]
    public void TellsLivingAndDeadMonstersFromOtherData(byte[] data, int idStart, CreatureSighting expected) =>
        Assert.Equal(expected, PacketScanner.GetSighting(data, idStart));

    [Fact]
    public void StaysOnOneMonsterUntilItDiesOrCannotBeHit()
    {
        var targets = new TargetSelector();
        var start = new DateTime(2026, 1, 1);
        DateTime At(double seconds) => start.AddSeconds(seconds);
        Assert.Equal(0u, targets.Pick(start));

        targets.Seen(1);
        targets.Seen(2);
        Assert.Equal(2u, targets.Pick(start));
        Assert.True(targets.IsChasing(At(2)));
        Assert.False(targets.IsChasing(At(4)));
        for (uint id = 10; id < 30; id++) targets.Seen(id);
        Assert.Equal(2u, targets.Pick(At(7)));
        targets.Hurt(2, At(7));
        targets.Hurt(29, At(13));
        Assert.Equal(2u, targets.Pick(At(14)));

        targets.Died(2);
        Assert.False(targets.IsChasing(At(14)));
        Assert.Equal(29u, targets.Pick(At(14)));
        targets.Died(5);
        Assert.Equal(28u, targets.Pick(At(22)));

        targets.Clear();
        Assert.Equal(0u, targets.Pick(At(23)));
    }

    [Fact]
    public void OldHistoryFilesWithoutResponseTimesStillLoad()
    {
        var config = new BotConfig { BotCount = 1 };
        using var sampler = new MetricsSampler(new BenchmarkRunner(config));
        var accumulator = new SessionAccumulator(config);
        accumulator.Observe(sampler.Sample());
        var json = System.Text.Json.Nodes.JsonNode.Parse(SessionHistory.ToJson(accumulator.Finish("Stopped", [])))!;
        foreach (var name in new[] { "CpuCores", "Response", "ResponseSession", "ProbeTimeouts", "LongestWaitMs", "Warning" })
            Assert.True(json["Final"]!.AsObject().Remove(name));
        var record = System.Text.Json.JsonSerializer.Deserialize<SessionRecord>(json.ToJsonString())!;
        Assert.Null(record.Final.ResponseSession);
        var lines = SessionHistory.ToCsv([record]).Split('\n');
        Assert.Equal(lines[0].Split(',').Length, lines[1].Split(',').Length);
    }
}
