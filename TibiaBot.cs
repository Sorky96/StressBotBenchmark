using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using StressBotBenchmark.Network;
using System.Net.Http;

namespace StressBotBenchmark
{
    public class TibiaBot
    {
        private readonly string _name;
        private readonly string _password;
        private readonly BotConfig _config;
        private readonly BotMetrics _metrics;
        private readonly uint[] _xteaKey = new uint[4];
        private static readonly HttpClient _httpClient = new HttpClient();
        
        private TcpClient? _client;
        private NetworkStream? _stream;
        private MessageReader? _reader;
        private CancellationTokenSource? _cts;
        private readonly SemaphoreSlim _writeLock = new SemaphoreSlim(1, 1);
        private volatile bool _inWorld = false;
        private bool _connected;
        private readonly TurnProbe _probe = new();
        private uint _ownId;

        public TibiaBot(string name, string password, BotConfig config, BotMetrics metrics)
        {
            _name = name;
            _password = password;
            _config = config;
            _metrics = metrics;
            var rand = new Random();
            for (int i = 0; i < 4; i++) _xteaKey[i] = (uint)rand.Next();
        }

        public string Name => _name;
        public bool InWorld => _inWorld;
        public double PendingProbeMs(long now) => _probe.PendingMs(now);

        public DateTime LastWalkTime { get; private set; } = DateTime.MinValue;
        public DateTime LastSpellTime { get; private set; } = DateTime.MinValue;
        public DateTime LastAttackTime { get; private set; } = DateTime.MinValue;
        public DateTime LastDamageTakenTime { get; private set; } = DateTime.MinValue;
        
        public int TrackedMonstersTotal { get { lock (_monsterLock) return _allSeenMonsters.Count; } }

        private volatile bool _running = false;

        public async Task StartAsync(CancellationToken cancellationToken = default)
        {
            _running = true;
            try
            {
                while (_running && !cancellationToken.IsCancellationRequested)
                {
                    using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    _cts = attempt;
                    try
                    {
                        if (_config.UseApiLogin && !await ApiLoginAsync(attempt.Token))
                            throw new IOException("API login failed");
                        await ConnectAndRunAsync(attempt.Token);
                    }
                    catch (Exception e) when (!_running || cancellationToken.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception e)
                    {
                        _metrics.IncDisconnects();
                        _metrics.Diagnostics.Record(e);
                        Console.WriteLine($"[Bot {_name}] Disconnected/Error: {e.Message}");
                    }
                    finally
                    {
                        _inWorld = false;
                        if (_connected) { _connected = false; _metrics.DecConnected(); }
                        _client?.Dispose();
                        _cts = null;
                    }
                    if (!_config.Reconnect || !_running || cancellationToken.IsCancellationRequested) break;
                    try { await Task.Delay(3000, cancellationToken); }
                    catch (OperationCanceledException) { break; }
                    if (_running && !cancellationToken.IsCancellationRequested) _metrics.IncReconnects();
                }
            }
            finally { _running = false; }
        }

        public void Stop()
        {
            _running = false;
            try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
            _client?.Close();
        }

        private async Task<bool> ApiLoginAsync(CancellationToken token)
        {
            string payload = System.Text.Json.JsonSerializer.Serialize(new { emailOrUsername = _name, password = _password });
            using var content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json");
            using var response = await _httpClient.PostAsync(_config.ApiLoginUrl, content, token);
            response.EnsureSuccessStatusCode();
            return true;
        }

        private async Task ConnectAndRunAsync(CancellationToken token)
        {
            _client = new TcpClient();
            await _client.ConnectAsync(_config.Host, _config.Port, token);
            _connected = true;
            _metrics.IncConnected();
            _stream = _client.GetStream();
            _reader = new MessageReader(_stream);
            _inWorld = false; // Reset
            Volatile.Write(ref _ownId, 0);
            _probe.Cancel();
            _targets.Clear();

            var challenge = await ReadMessageAsync(token);
            if (challenge.Length < 12 || challenge.Span[6] != 0x1F)
                throw new Exception("Invalid challenge received");
            
            uint ts = BitConverter.ToUInt32(challenge.Span[7..]);
            byte rand = challenge.Span[11];

            await SendLoginMessageAsync(ts, rand, token);

            var readTask = ReadLoopAsync(token);
            var walkTask = WalkLoopAsync(token);
            var chatTask = ChatLoopAsync(token);
            var spellTask = SpellLoopAsync(token);
            var attackTask = AttackLoopAsync(token);
            var probeTask = LatencyProbeLoopAsync(token);

            await Task.WhenAny(readTask, walkTask, chatTask, spellTask, attackTask, probeTask);
            _cts?.Cancel();
            await Task.WhenAll(readTask, walkTask, chatTask, spellTask, attackTask, probeTask);
        }

        private async Task SendLoginMessageAsync(uint ts, byte rand, CancellationToken token)
        {
            var rsaBytes = new OutputMessage();
            rsaBytes.AddU8(0);
            for (int i = 0; i < 4; i++) rsaBytes.AddU32(_xteaKey[i]);
            rsaBytes.AddU8(0); // MISSING BYTE FOUND in padding specification
            long tokenTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30;
            rsaBytes.AddString($"{_name}\n{_password}\n\n{tokenTime}");
            rsaBytes.AddString(_name);
            rsaBytes.AddU32(ts);
            rsaBytes.AddU8(rand);
            
            byte[] rawRsa = rsaBytes.GetBuffer();
            byte[] paddedRsa = new byte[128];
            Array.Copy(rawRsa, paddedRsa, rawRsa.Length);
            byte[] encryptedRsa = Rsa.Encrypt(paddedRsa);

            var msg = new OutputMessage();
            msg.AddU16(3); // OS
            msg.AddU16(1098); // Protocol
            msg.AddBytes(new byte[7]);
            msg.AddBytes(encryptedRsa);

            var payload = msg.GetBuffer();
            byte[] final = new byte[payload.Length + 3];
            final[0] = (byte)((payload.Length + 1) & 0xFF);
            final[1] = (byte)(((payload.Length + 1) >> 8) & 0xFF);
            final[2] = 0x00;
            Array.Copy(payload, 0, final, 3, payload.Length);
            
            _metrics.AddBytesOut(final.Length);
            _metrics.IncSent();

            var sw = Stopwatch.StartNew();
            await _stream!.WriteAsync(final, token);
            sw.Stop();
            _metrics.AddDrainMs(sw.Elapsed.TotalMilliseconds);
        }



        private async ValueTask<Memory<byte>> ReadMessageAsync(CancellationToken token)
        {
            var message = await _reader!.ReadAsync(token);
            _metrics.IncPacketsIn();
            _metrics.AddBytesIn((long)message.Length + 2);
            return message;
        }

        private async Task ReadLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                var message = await ReadMessageAsync(token);
                if (ProcessMessage(message.Span, Stopwatch.GetTimestamp())) await SendPingBackAsync(token);
            }
        }

        private bool _fightModesSent = false;
        private readonly TargetSelector _targets = new();
        private readonly HashSet<uint> _allSeenMonsters = new();
        private readonly object _monsterLock = new();

        private DateTime _lastPingBack = DateTime.MinValue;

        /// <summary>Returns true if a ping should be answered.</summary>
        private bool ProcessMessage(Span<byte> message, long receivedAt)
        {
            if (!MessageReader.TryDecrypt(message, _xteaKey, out var payload)) return false;

            if (!_inWorld)
            {
                _inWorld = true;
                _fightModesSent = false;
            }

            if (_config.EnableLatencyProbe) CheckProbe(payload, receivedAt);

            var now = DateTime.UtcNow;
            int offset = 0;
            while (PacketScanner.TryNextMonsterId(payload, ref offset, out uint id))
            {
                lock (_monsterLock) _allSeenMonsters.Add(id);

                switch (PacketScanner.GetSighting(payload, offset - 1))
                {
                    case CreatureSighting.Visible: _targets.Seen(id); break;
                    case CreatureSighting.Hurt: _targets.Hurt(id, now); break;
                    case CreatureSighting.Dead: _targets.Died(id); break;
                }
            }

            if (PacketScanner.HasDamageTaken(payload)) LastDamageTakenTime = now;
            if (PacketScanner.HasDamageDealt(payload)) LastAttackTime = now;

            // 0x1D also occurs as ordinary data, and one answer per second is plenty to stay online.
            if (now - _lastPingBack < TimeSpan.FromSeconds(1) || !PacketScanner.MayContainPing(payload)) return false;
            _lastPingBack = now;
            return true;
        }

        private void CheckProbe(ReadOnlySpan<byte> payload, long receivedAt)
        {
            if (_ownId == 0)
            {
                if (PacketScanner.TryGetOwnId(payload, out uint id)) Volatile.Write(ref _ownId, id);
                return;
            }

            int offset = 0;
            while (PacketScanner.TryNextTurn(payload, _ownId, ref offset, out int direction))
            {
                if (_probe.TryComplete(direction, receivedAt, out double ms)) _metrics.Response.Record(ms, receivedAt);
            }
        }

        private async Task LatencyProbeLoopAsync(CancellationToken token)
        {
            if (!_config.EnableLatencyProbe) { await Task.Delay(-1, token); return; }
            var rand = new Random();
            int interval = Math.Max(1, (int)_config.LatencyProbeIntervalMs);
            await Task.Delay(rand.Next(interval), token);

            while (!token.IsCancellationRequested)
            {
                await Task.Delay(interval, token);
                if (Volatile.Read(ref _ownId) == 0) continue;

                double pending = _probe.PendingMs(Stopwatch.GetTimestamp());
                if (pending > 0)
                {
                    if (pending < _config.LatencyProbeTimeoutMs) continue;
                    _probe.Cancel();
                    _metrics.IncProbeTimeouts();
                }

                var (first, second) = _probe.Begin(rand, Stopwatch.GetTimestamp());
                await SendTurnAsync(first, token);
                await SendTurnAsync(second, token);
            }
        }

        private Task SendTurnAsync(int direction, CancellationToken token)
        {
            var msg = new OutputMessage();
            msg.AddU8((byte)(0x6F + direction)); // TURN north, east, south, west
            return SendRawGameMessageAsync(msg, token);
        }

        private async Task SendPingBackAsync(CancellationToken token)
        {
            var msg = new OutputMessage();
            msg.AddU8(0x1E); // PINGBACK
            await SendRawGameMessageAsync(msg, token);
            _metrics.IncPingbacks();
        }

        private async Task SendRawGameMessageAsync(OutputMessage msg, CancellationToken token)
        {
            byte[] inner = msg.GetBuffer();
            var innerWrapper = new OutputMessage();
            innerWrapper.AddU16((ushort)inner.Length);
            innerWrapper.AddBytes(inner);
            byte[] toEncrypt = innerWrapper.GetBuffer();

            int pad = (8 - toEncrypt.Length % 8) % 8;
            byte[] padded = new byte[toEncrypt.Length + pad];
            Array.Copy(toEncrypt, padded, toEncrypt.Length);
            Xtea.Encrypt(padded, _xteaKey);

            byte[] packet = new byte[padded.Length + 6];
            packet[0] = (byte)((padded.Length + 4) & 0xFF);
            packet[1] = (byte)(((padded.Length + 4) >> 8) & 0xFF);
            
            uint checksum = Adler32(padded);
            packet[2] = (byte)(checksum & 0xFF);
            packet[3] = (byte)((checksum >> 8) & 0xFF);
            packet[4] = (byte)((checksum >> 16) & 0xFF);
            packet[5] = (byte)((checksum >> 24) & 0xFF);
            
            Array.Copy(padded, 0, packet, 6, padded.Length);

            await _writeLock.WaitAsync(token);
            try
            {
                await _stream!.WriteAsync(packet, token);
                _metrics.IncSent();
                _metrics.AddBytesOut(packet.Length);
            }
            finally
            {
                _writeLock.Release();
            }
        }

        private uint Adler32(byte[] data)
        {
            uint a = 1, b = 0;
            foreach (byte val in data)
            {
                a = (a + val) % 65521;
                b = (b + a) % 65521;
            }
            return (b << 16) | a;
        }

        private async Task WalkLoopAsync(CancellationToken token)
        {
            if (!_config.EnableRandomWalk) { await Task.Delay(-1, token); return; }
            var rand = new Random();
            byte[] walks = { 0x65, 0x66, 0x67, 0x68 };
            await Task.Delay(rand.Next(100, 3000), token); // Initial spawn spread

            while (!token.IsCancellationRequested)
            {
                int jitter = rand.Next((int)(-(_config.WalkIntervalMs * 0.2)), (int)(_config.WalkIntervalMs * 0.2));
                await Task.Delay((int)_config.WalkIntervalMs + jitter, token);
                if (!_inWorld) continue;

                // Only pause random wandering if ChaseMode is ENFORCED AND we are actively fighting!
                if (_config.EnableChaseMode && (DateTime.UtcNow - LastAttackTime).TotalSeconds < 5) continue;
                // A step of our own would interrupt the walk to a new target.
                if (_config.EnableChaseMode && _targets.IsChasing(DateTime.UtcNow)) continue;
                
                var msg = new OutputMessage();
                msg.AddU8(walks[rand.Next(walks.Length)]);
                await SendRawGameMessageAsync(msg, token);
                _metrics.IncWalks();
                LastWalkTime = DateTime.UtcNow;
            }
        }

        private async Task ChatLoopAsync(CancellationToken token)
        {
            if (!_config.EnableChat) { await Task.Delay(-1, token); return; }
            Random rand = new Random();
            await Task.Delay(rand.Next(500, 4000), token);

            while (!token.IsCancellationRequested)
            {
                int jitter = rand.Next((int)(-(_config.ChatIntervalMs * 0.2)), (int)(_config.ChatIntervalMs * 0.2));
                await Task.Delay((int)_config.ChatIntervalMs + jitter, token);
                if (!_inWorld) continue;
                
                var msg = new OutputMessage();
                msg.AddU8(0x96); // TALK
                msg.AddU8(1);
                msg.AddString($"Hello_im_csharp_bot_{_name}");
                await SendRawGameMessageAsync(msg, token);
                _metrics.IncChats();
            }
        }

        private async Task SpellLoopAsync(CancellationToken token)
        {
            if (!_config.EnableSpell) { await Task.Delay(-1, token); return; }
            Random rand = new Random();
            await Task.Delay(rand.Next(200, 2000), token);

            while (!token.IsCancellationRequested)
            {
                int jitter = rand.Next((int)(-(_config.SpellIntervalMs * 0.2)), (int)(_config.SpellIntervalMs * 0.2));
                await Task.Delay((int)_config.SpellIntervalMs + jitter, token);
                if (!_inWorld) continue;
                
                var msg = new OutputMessage();
                msg.AddU8(0x96); // TALK
                msg.AddU8(1);
                msg.AddString(_config.SpellText);
                await SendRawGameMessageAsync(msg, token);
                _metrics.IncSpells();
                LastSpellTime = DateTime.UtcNow;
            }
        }

        private async Task AttackLoopAsync(CancellationToken token)
        {
            if (!_config.EnableAttack) { await Task.Delay(-1, token); return; }
            Random rand = new Random();
            await Task.Delay(rand.Next(1000, 4000), token);

            while (!token.IsCancellationRequested)
            {
                int jitter = rand.Next((int)(-(_config.AttackScanIntervalMs * 0.2)), (int)(_config.AttackScanIntervalMs * 0.2));
                await Task.Delay((int)_config.AttackScanIntervalMs + jitter, token);
                if (!_inWorld) continue;

                if (!_fightModesSent)
                {
                    var modeMsg = new OutputMessage();
                    modeMsg.AddU8(0xA0); // CHANGE FIGHT MODES
                    modeMsg.AddU8(_config.FightMode); // 1 = Offensive, etc
                    modeMsg.AddU8((byte)(_config.EnableChaseMode ? 1 : 0)); // 1 = Chase, 0 = Stand
                    modeMsg.AddU8((byte)(_config.SafeFight ? 1 : 0));
                    await SendRawGameMessageAsync(modeMsg, token);
                    _fightModesSent = true;
                }

                uint targetId = _targets.Pick(DateTime.UtcNow);
                if (targetId != 0)
                {
                    var attackMsg = new OutputMessage();
                    attackMsg.AddU8(0xA1); // ATTACK
                    attackMsg.AddU32(targetId);
                    await SendRawGameMessageAsync(attackMsg, token);
                    _metrics.IncAttacks();
                }
            }
        }
    }
}
