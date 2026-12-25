using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace StressBotBenchmark.Network
{
    /// <summary>Reads length-prefixed messages into one reused buffer.</summary>
    public sealed class MessageReader
    {
        private readonly BufferedStream _stream;
        private readonly byte[] _sizeHeader = new byte[2];
        private byte[] _body = new byte[4096];

        public MessageReader(Stream stream) => _stream = new BufferedStream(stream, 8192);

        /// <summary>Returns the message without its size header. Valid until the next call.</summary>
        public async ValueTask<Memory<byte>> ReadAsync(CancellationToken token)
        {
            await _stream.ReadExactlyAsync(_sizeHeader, token);
            int size = _sizeHeader[0] | (_sizeHeader[1] << 8);
            if (_body.Length < size) _body = new byte[Math.Max(size, _body.Length * 2)];
            var message = _body.AsMemory(0, size);
            await _stream.ReadExactlyAsync(message, token);
            return message;
        }

        /// <summary>Decrypts a game message (checksum, then XTEA data) in place and returns its payload.</summary>
        public static bool TryDecrypt(Span<byte> message, uint[] key, out ReadOnlySpan<byte> payload)
        {
            payload = default;
            if (message.Length < 12 || (message.Length - 4) % 8 != 0) return false;
            Span<byte> data = message[4..];
            Xtea.Decrypt(data, key);
            int length = data[0] | (data[1] << 8);
            payload = data.Slice(2, Math.Min(length, data.Length - 2));
            return true;
        }
    }
}
