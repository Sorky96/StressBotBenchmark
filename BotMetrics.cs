using System.Threading;

namespace StressBotBenchmark
{
    public class BotMetrics
    {
        public BenchmarkDiagnostics Diagnostics { get; } = new();
        public LatencyTracker Response { get; } = new();
        public LatencyTracker TimerLateness { get; } = new();
        private int _probeTimeouts;
        public int ProbeTimeouts => Volatile.Read(ref _probeTimeouts);
        public void IncProbeTimeouts() => Interlocked.Increment(ref _probeTimeouts);

        private int _connected;
        public int ConnectedCount => Volatile.Read(ref _connected);
        public void IncConnected() => Interlocked.Increment(ref _connected);
        public void DecConnected() => Interlocked.Decrement(ref _connected);
        
        private int _enqueued;
        private long _sent;
        private int _dropped;
        private int _queueFull;
        private int _pingbacks;
        private int _walks;
        private int _chats;
        private int _spells;
        private int _attacks;
        private int _reconnects;
        private int _disconnects;
        private long _packetsIn;
        private long _bytesIn;
        private long _bytesOut;

        private double _drainMsSum;
        private int _drainSamples;
        private double _maxSendLagMs;
        private readonly object _lagLock = new object();
        
        public int Enqueued => Volatile.Read(ref _enqueued);
        public long Sent => Interlocked.Read(ref _sent);
        public int Dropped => Volatile.Read(ref _dropped);
        public int QueueFull => Volatile.Read(ref _queueFull);
        public int Pingbacks => Volatile.Read(ref _pingbacks);
        public int Walks => Volatile.Read(ref _walks);
        public int Chats => Volatile.Read(ref _chats);
        public int Spells => Volatile.Read(ref _spells);
        public int Attacks => Volatile.Read(ref _attacks);
        public int Reconnects => Volatile.Read(ref _reconnects);
        public int Disconnects => Volatile.Read(ref _disconnects);
        public long PacketsIn => Interlocked.Read(ref _packetsIn);
        public long BytesIn => Interlocked.Read(ref _bytesIn);
        public long BytesOut => Interlocked.Read(ref _bytesOut);

        public double AvgDrainMs { get { lock (_lagLock) return _drainSamples > 0 ? _drainMsSum / _drainSamples : 0; } }
        public double MaxSendLagMs { get { lock (_lagLock) return _maxSendLagMs; } }

        public void IncEnqueued() => Interlocked.Increment(ref _enqueued);
        public void IncSent() => Interlocked.Increment(ref _sent);
        public void IncDropped() => Interlocked.Increment(ref _dropped);
        public void IncQueueFull() => Interlocked.Increment(ref _queueFull);
        public void IncPingbacks() => Interlocked.Increment(ref _pingbacks);
        public void IncWalks() => Interlocked.Increment(ref _walks);
        public void IncChats() => Interlocked.Increment(ref _chats);
        public void IncSpells() => Interlocked.Increment(ref _spells);
        public void IncAttacks() => Interlocked.Increment(ref _attacks);
        public void IncReconnects() => Interlocked.Increment(ref _reconnects);
        public void IncDisconnects() => Interlocked.Increment(ref _disconnects);
        public void IncPacketsIn() => Interlocked.Increment(ref _packetsIn);
        public void AddBytesIn(long b) => Interlocked.Add(ref _bytesIn, b);
        public void AddBytesOut(long b) => Interlocked.Add(ref _bytesOut, b);

        public void AddDrainMs(double ms)
        {
            lock (_lagLock)
            {
                _drainMsSum += ms;
                _drainSamples++;
                if (ms > _maxSendLagMs) _maxSendLagMs = ms;
            }
        }
    }
}
