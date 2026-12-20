using System.Buffers.Binary;

namespace SDRDSP;

/// <summary>
/// Intermediate framed packet produced by <see cref="PacketFramer.DecodeFrameFromBits"/>.
/// </summary>
public sealed record FrameResult(
    int PreambleBits,
    bool Inverted,
    byte[] SyncBytes,
    int LengthByte,
    byte[] Payload,
    byte[] CrcBytes,
    bool CrcOk,
    byte[] RawAfter);

/// <summary>
/// Preamble detection, sync-word alignment, bit packing, and CRC-16-CCITT framing utilities.
/// </summary>
public static class PacketFramer
{
    /// <summary>Locates the first alternating bit run (<c>1010...</c> or <c>0101...</c>) of at least <paramref name="minPreambleBits"/> bits.</summary>
    public static (int Start, int End)? FindPreambleEnd(byte[] bits, int minPreambleBits)
    {
        if (bits.Length < minPreambleBits + 32)
            return null;

        int runStart = 0;
        int runLen = 0;
        for (int i = 1; i < bits.Length; i++)
        {
            if (bits[i] != bits[i - 1])
            {
                if (runLen == 0)
                    runStart = i - 1;
                runLen++;
            }
            else
            {
                if (runLen + 1 >= minPreambleBits)
                    return (runStart, i);
                runLen = 0;
            }
        }

        if (runLen + 1 >= minPreambleBits)
            return (runStart, bits.Length);
        return null;
    }

    /// <summary>Finds the preamble break, aligns to <paramref name="expectedSync"/> if nearby (checking polarity), and extracts payload and CRC.</summary>
    public static FrameResult? DecodeFrameFromBits(byte[] bits, byte[] expectedSync, int minPreambleBits)
    {
        var pre = FindPreambleEnd(bits, minPreambleBits);
        if (pre is null)
            return null;

        int preStart = pre.Value.Start;
        int preEnd = pre.Value.End;
        int preLen = preEnd - preStart;
        int syncLenBits = expectedSync.Length * 8;

        int searchStart = Math.Max(preStart, preEnd - 8);
        int searchEnd = Math.Min(bits.Length - syncLenBits, preEnd + 48);
        if (searchEnd < searchStart)
            return null;

        FrameResult? ExtractAt(int syncPos, byte[] bitArr, bool inverted)
        {
            byte[] syncBytes = BitsToBytes(bitArr, syncPos, syncLenBits);
            int afterStart = syncPos + syncLenBits;
            int afterLen = bitArr.Length - afterStart;
            if (afterLen < 8)
                return null;

            byte[] rawAfter = BitsToBytes(bitArr, afterStart, (afterLen / 8) * 8);
            int pktLen = rawAfter[0];
            if (pktLen is >= 1 and <= 63 && rawAfter.Length >= 1 + pktLen)
            {
                byte[] payload = rawAfter.AsSpan(1, pktLen).ToArray();
                int crcLen = Math.Min(2, rawAfter.Length - (1 + pktLen));
                byte[] crcBytes = crcLen > 0 ? rawAfter.AsSpan(1 + pktLen, crcLen).ToArray() : [];
                bool crcOk = false;
                if (crcLen == 2)
                {
                    ushort calc = Crc16Ibm(payload);
                    ushort rxBe = BinaryPrimitives.ReadUInt16BigEndian(crcBytes);
                    crcOk = calc == rxBe;
                }
                int sliceLen = Math.Min(rawAfter.Length, 1 + pktLen + 2);
                return new FrameResult(preLen, inverted, syncBytes, pktLen, payload, crcBytes, crcOk, rawAfter.AsSpan(0, sliceLen).ToArray());
            }

            return new FrameResult(preLen, inverted, syncBytes, pktLen, [], [], false, rawAfter.AsSpan(0, Math.Min(16, rawAfter.Length)).ToArray());
        }

        bool MatchesSyncAt(byte[] bitArr, int pos)
        {
            for (int i = 0; i < expectedSync.Length; i++)
            {
                int val = 0;
                int baseIdx = pos + i * 8;
                for (int k = 0; k < 8; k++)
                    val = (val << 1) | (bitArr[baseIdx + k] & 1);
                if (val != expectedSync[i])
                    return false;
            }
            return true;
        }

        // Prefer a CRC-valid sync match; lazily allocate inverted bits only if needed.
        FrameResult? firstSyncMatch = null;
        for (int inv = 0; inv < 2; inv++)
        {
            byte[] arr = bits;
            if (inv == 1)
            {
                if (firstSyncMatch is not null)
                    break;
                arr = new byte[bits.Length];
                for (int i = 0; i < bits.Length; i++)
                    arr[i] = (byte)(1 - bits[i]);
            }

            for (int pos = searchStart; pos <= searchEnd; pos++)
            {
                if (!MatchesSyncAt(arr, pos))
                    continue;
                var candidate = ExtractAt(pos, arr, inv == 1);
                if (candidate is null)
                    continue;
                if (candidate.CrcOk)
                    return candidate;
                firstSyncMatch ??= candidate;
            }
        }

        if (firstSyncMatch is not null)
            return firstSyncMatch;

        // Do not filter on sync word: record whatever follows the preamble.
        return ExtractAt(preEnd, bits, false);
    }

    /// <summary>Packs <paramref name="bitCount"/> MSB-first bits starting at <paramref name="offset"/> into bytes.</summary>
    public static byte[] BitsToBytes(byte[] bits, int offset, int bitCount)
    {
        int byteCount = bitCount / 8;
        byte[] result = new byte[byteCount];
        for (int b = 0; b < byteCount; b++)
        {
            int val = 0;
            int baseIdx = offset + b * 8;
            for (int k = 0; k < 8; k++)
                val = (val << 1) | (bits[baseIdx + k] & 1);
            result[b] = (byte)val;
        }
        return result;
    }

    /// <summary>Computes unreflected CRC-16/IBM (Si446x <c>PKT_CRC_CONFIG=0x04</c>) over <paramref name="data"/> using seed <c>0xFFFF</c> and polynomial <c>0x8005</c>.</summary>
    public static ushort Crc16Ibm(ReadOnlySpan<byte> data, ushort seed = 0xFFFF, ushort poly = 0x8005)
    {
        ushort crc = seed;
        foreach (byte b in data)
        {
            crc ^= (ushort)(b << 8);
            for (int i = 0; i < 8; i++)
                crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ poly) : (ushort)(crc << 1);
        }
        return crc;
    }

    /// <summary>Computes CRC-16-CCITT over <paramref name="data"/> using the specified seed and polynomial.</summary>
    public static ushort Crc16Ccitt(ReadOnlySpan<byte> data, ushort seed = 0xFFFF, ushort poly = 0x1021) =>
        Crc16Ibm(data, seed, poly);
}
