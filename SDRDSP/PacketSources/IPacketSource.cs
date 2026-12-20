namespace SDRDSP.PacketSources;

/// <summary>
/// A decoded packet emitted by any <see cref="IPacketSource"/> implementation along with optional source context.
/// </summary>
/// <param name="Packet">Decoded packet containing RF metadata, raw bytes, and parsed ARC Pulse2 frame.</param>
/// <param name="SourceKind">Source identifier (<c>si4463</c>, <c>sdr</c>, <c>cu8</c>, <c>cf32</c>, or <c>survey</c>).</param>
/// <param name="SourcePath">Optional file path associated with this packet (e.g. a saved <c>.cu8</c> segment).</param>
/// <param name="TimestampUtc">Wall-clock UTC timestamp when available (live SDR, Si4463, or survey replay).</param>
/// <param name="InputSampleRate">Input IQ sample rate in Hz when applicable.</param>
/// <param name="TuneFrequencyHz">Tuned RF center frequency in Hz when applicable.</param>
/// <param name="TargetFrequencyHz">Target RF signal frequency in Hz when applicable.</param>
public sealed record PacketSourceEvent(
    DecodedPacket Packet,
    string SourceKind,
    string? SourcePath = null,
    DateTimeOffset? TimestampUtc = null,
    int? InputSampleRate = null,
    int? TuneFrequencyHz = null,
    int? TargetFrequencyHz = null);

/// <summary>
/// Common asynchronous stream abstraction for packet sources (Si4463, live SDR, single IQ file, or survey folder).
/// </summary>
public interface IPacketSource
{
    /// <summary>
    /// Streams decoded packets until the source finishes or <paramref name="cancellationToken"/> is cancelled.
    /// </summary>
    IAsyncEnumerable<PacketSourceEvent> ReadPacketsAsync(CancellationToken cancellationToken = default);
}
