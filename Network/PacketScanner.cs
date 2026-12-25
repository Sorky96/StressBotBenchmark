using System;
using System.Buffers.Binary;

namespace StressBotBenchmark.Network
{
    public enum CreatureSighting { None, Visible, Hurt, Dead }

    /// <summary>
    /// Finds the few things a bot reacts to without parsing the whole protocol.
    /// Built on Span.IndexOf, which is vectorized: scanning is the hottest path of the benchmark.
    /// </summary>
    public static class PacketScanner
    {
        /// <summary>
        /// Finds the next monster ID (0x40000000 - 0x401FFFFF) at or after <paramref name="offset"/>
        /// and moves the offset past its first byte.
        /// </summary>
        public static bool TryNextMonsterId(ReadOnlySpan<byte> data, ref int offset, out uint id)
        {
            while (offset <= data.Length - 4)
            {
                int hit = data[(offset + 3)..].IndexOf((byte)0x40);
                if (hit < 0) break;
                int start = offset + hit;
                offset = start + 1;
                if (data[start + 2] < 0x20)
                {
                    id = BinaryPrimitives.ReadUInt32LittleEndian(data[start..]);
                    return true;
                }
            }
            offset = data.Length;
            id = 0;
            return false;
        }

        /// <summary>
        /// Tells what the bytes around a creature ID say about it. None means the ID may just be unrelated data.
        /// </summary>
        public static CreatureSighting GetSighting(ReadOnlySpan<byte> data, int idStart)
        {
            // Health update: 0x8C, ID, percent
            if (idStart >= 1 && data[idStart - 1] == 0x8C && idStart + 4 < data.Length)
            {
                byte percent = data[idStart + 4];
                if (percent == 0) return CreatureSighting.Dead;
                if (percent <= 100) return CreatureSighting.Hurt;
            }
            // Known creature 0x62, turned creature 0x63, new creature 0x61 (after the ID it replaces)
            if (idStart >= 2 && data[idStart - 1] == 0 && data[idStart - 2] is 0x62 or 0x63) return CreatureSighting.Visible;
            if (idStart >= 6 && data[idStart - 5] == 0 && data[idStart - 6] == 0x61) return CreatureSighting.Visible;
            return CreatureSighting.None;
        }

        /// <summary>Finds the bot's own creature ID in the 10.98 login packet (0x17, ID, beat duration 50, double precision 3).</summary>
        public static bool TryGetOwnId(ReadOnlySpan<byte> data, out uint id)
        {
            id = 0;
            for (int i = 0; i <= data.Length - 8; i++)
            {
                int hit = data[i..^7].IndexOf((byte)0x17);
                if (hit < 0) return false;
                i += hit;
                if (data[i + 5] != 0x32 || data[i + 6] != 0 || data[i + 7] != 3) continue;
                uint value = BinaryPrimitives.ReadUInt32LittleEndian(data[(i + 1)..]);
                if (value is < 0x10000000 or >= 0x40000000) continue;
                id = value;
                return true;
            }
            return false;
        }

        /// <summary>Finds the next turn (thing 0x63, creature ID, direction) of a creature.</summary>
        public static bool TryNextTurn(ReadOnlySpan<byte> data, uint creatureId, ref int offset, out int direction)
        {
            Span<byte> pattern = stackalloc byte[6];
            BinaryPrimitives.WriteUInt16LittleEndian(pattern, 0x63);
            BinaryPrimitives.WriteUInt32LittleEndian(pattern[2..], creatureId);
            direction = -1;
            if (offset >= data.Length) return false;
            int hit = data[offset..].IndexOf(pattern);
            if (hit < 0 || offset + hit + 6 >= data.Length) return false;
            direction = data[offset + hit + 6];
            offset += hit + 7;
            return true;
        }

        public static bool HasDamageTaken(ReadOnlySpan<byte> data) => data.IndexOf("You lose "u8) >= 0;

        public static bool HasDamageDealt(ReadOnlySpan<byte> data) => data.IndexOf("your attack"u8) >= 0;

        public static bool MayContainPing(ReadOnlySpan<byte> data) => data.IndexOf((byte)0x1D) >= 0;
    }
}
