using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace SDRDSP.PacketSources;

/// <summary>
/// Raw packet delivered by an on-chip Si4463 RX FIFO read.
/// </summary>
/// <param name="Payload">Payload bytes (Field 2, excluding the leading length byte and trailing CRC).</param>
/// <param name="CrcBytes">Trailing 2-byte CRC read from the FIFO, if captured.</param>
/// <param name="RssiDbm">Latched RSSI reported by <c>GET_MODEM_STATUS</c>, in dBm.</param>
/// <param name="AfcHz">AFC frequency offset reported by the Si4463, in Hz.</param>
/// <param name="TimestampUtc">UTC timestamp when the packet was received.</param>
/// <param name="SyncWord">Configured sync word in uppercase hex (defaults to <c>2DD42DD4</c>).</param>
public sealed record Si4463RawPacket(
    byte[] Payload,
    byte[] CrcBytes,
    double RssiDbm,
    double AfcHz,
    DateTimeOffset TimestampUtc,
    string SyncWord = "2DD42DD4");

/// <summary>
/// Hardware adapter interface allowing <see cref="Si4463PacketSource"/> to consume packets
/// from a Si4463 driver (e.g. <c>NetSi446x</c>) or test fake without a hard assembly dependency.
/// </summary>
public interface ISi4463PacketReader
{
    /// <summary>
    /// Waits for and returns the next received packet, or <c>null</c> when the stream ends.
    /// </summary>
    Task<Si4463RawPacket?> ReadNextPacketAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Adapts on-chip Si4463 RX FIFO packets into the standard <see cref="DecodedPacket"/> / <see cref="ArcPulse2FrameInfo"/> stream.
/// </summary>
public sealed class Si4463PacketSource : IPacketSource
{
    private readonly ISi4463PacketReader _reader;
    private readonly string _expectedSyncHex;
    private readonly int _symbolRate;
    private readonly int _targetFrequencyHz;

    /// <summary>
    /// Initializes a new Si4463 packet source wrapping <paramref name="reader"/>.
    /// </summary>
    public Si4463PacketSource(
        ISi4463PacketReader reader,
        string expectedSyncHex = "2DD42DD4",
        int symbolRate = 40_000,
        int targetFrequencyHz = Capture.CenterFrequency)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _expectedSyncHex = expectedSyncHex;
        _symbolRate = symbolRate;
        _targetFrequencyHz = targetFrequencyHz;
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<PacketSourceEvent> ReadPacketsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        int seq = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            Si4463RawPacket? rx = await _reader.ReadNextPacketAsync(cancellationToken);
            if (rx is null)
                yield break;

            seq++;
            bool crcOk = false;
            if (rx.CrcBytes.Length == 2)
            {
                ushort calc = PacketFramer.Crc16Ibm(rx.Payload);
                ushort got = BinaryPrimitives.ReadUInt16BigEndian(rx.CrcBytes);
                crcOk = calc == got;
            }

            bool syncMatch = string.Equals(rx.SyncWord, _expectedSyncHex, StringComparison.OrdinalIgnoreCase);
            byte[] rawAfter = new byte[1 + rx.Payload.Length + rx.CrcBytes.Length];
            rawAfter[0] = (byte)rx.Payload.Length;
            rx.Payload.CopyTo(rawAfter, 1);
            rx.CrcBytes.CopyTo(rawAfter, 1 + rx.Payload.Length);

            var rf = new RfInfo(
                PeakRssiDb: Math.Round(rx.RssiDbm, 2),
                SnrDb: 0.0,
                CfoHz: Math.Round(rx.AfcHz, 1),
                SampleCount: rawAfter.Length * 8,
                SampleRate: _symbolRate,
                PreambleBits: 0,
                PolarityInverted: false);
            var raw = new RawPacket(
                SyncWord: rx.SyncWord.ToUpperInvariant(),
                SyncMatchesExpected: syncMatch,
                LengthByte: rx.Payload.Length,
                PayloadHex: Convert.ToHexString(rx.Payload),
                CrcHex: Convert.ToHexString(rx.CrcBytes),
                CrcOk: crcOk,
                RawHexAfterPreamble: Convert.ToHexString(rawAfter));
            var frame = (syncMatch || crcOk)
                ? ArcPulse2FrameInfo.Parse(rx.Payload)
                : UnknownFrameInfo.FromPayload(rx.Payload);

            var pkt = new DecodedPacket(seq, 0, rf, raw, frame);
            yield return new PacketSourceEvent(
                pkt,
                SourceKind: "si4463",
                TimestampUtc: rx.TimestampUtc,
                TargetFrequencyHz: _targetFrequencyHz);
        }
    }
}
