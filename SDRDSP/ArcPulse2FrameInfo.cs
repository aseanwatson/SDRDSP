using System.Text.Json.Serialization;

namespace SDRDSP;

/// <summary>
/// Base class for parsed ARC Pulse2 RF frame payloads, serialized polymorphically with a <c>frame_type</c> discriminator.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "frame_type")]
[JsonDerivedType(typeof(CommandFrameInfo), "command")]
[JsonDerivedType(typeof(TelemetryFrameInfo), "telemetry")]
[JsonDerivedType(typeof(RemoteFrameInfo), "remote")]
[JsonDerivedType(typeof(StatusFrameInfo), "status")]
[JsonDerivedType(typeof(AckFrameInfo), "ack")]
[JsonDerivedType(typeof(UnknownFrameInfo), "unknown")]
public abstract record ArcPulse2FrameInfo(
    [property: JsonPropertyName("header_hex")] string? HeaderHex,
    [property: JsonPropertyName("hop")] int? Hop,
    [property: JsonPropertyName("is_repeater")] bool? IsRepeater)
{
    /// <summary>Attempts each known frame parser in order, falling back to <see cref="UnknownFrameInfo"/> if unrecognized.</summary>
    public static ArcPulse2FrameInfo Parse(ReadOnlySpan<byte> payload) =>
        (ArcPulse2FrameInfo?)CommandFrameInfo.TryParse(payload)
        ?? (ArcPulse2FrameInfo?)TelemetryFrameInfo.TryParse(payload)
        ?? (ArcPulse2FrameInfo?)RemoteFrameInfo.TryParse(payload)
        ?? (ArcPulse2FrameInfo?)StatusFrameInfo.TryParse(payload)
        ?? (ArcPulse2FrameInfo?)AckFrameInfo.TryParse(payload)
        ?? UnknownFrameInfo.FromPayload(payload);

    /// <summary>Extracts the 2-byte header and hop fields shared by all ARC Pulse2 frames.</summary>
    protected static (string Header, int? Hop, bool? IsRepeater) ParseCommon(ReadOnlySpan<byte> payload)
    {
        string header = Convert.ToHexString(payload[..2]);
        int? hop = (payload[0] & 0x0F) switch
        {
            2 => 0,
            5 => 1,
            _ => null,
        };
        return (header, hop, hop.HasValue ? hop.Value > 0 : null);
    }
}

/// <summary>Parsed hub command/poll frame (<c>12E1</c> original, <c>15E1</c> repeater).</summary>
public sealed record CommandFrameInfo(
    string? HeaderHex,
    int? Hop,
    bool? IsRepeater,
    [property: JsonPropertyName("command_trailer")] string? CommandTrailer)
    : ArcPulse2FrameInfo(HeaderHex, Hop, IsRepeater)
{
    /// <summary>Parses a <c>12E1</c>/<c>15E1</c> command frame, or returns <c>null</c> if unrecognized.</summary>
    public static CommandFrameInfo? TryParse(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 2 || (payload[0], payload[1]) is not ((0x12, 0xE1) or (0x15, 0xE1)))
            return null;
        var (header, hop, isRepeater) = ParseCommon(payload);
        string? trailer = payload.Length == 17 ? Convert.ToHexString(payload.Slice(14, 3)) : null;
        return new CommandFrameInfo(header, hop, isRepeater, trailer);
    }
}

/// <summary>Parsed motor telemetry frame (<c>12E2</c> original, <c>15E2</c> repeater) carrying position and tilt on 21-byte frames.</summary>
public sealed record TelemetryFrameInfo(
    string? HeaderHex,
    int? Hop,
    bool? IsRepeater,
    [property: JsonPropertyName("motion_flags")] string? MotionFlags,
    [property: JsonPropertyName("closed_percent")] int? ClosedPercent,
    [property: JsonPropertyName("tilt_degrees")] int? TiltDegrees)
    : ArcPulse2FrameInfo(HeaderHex, Hop, IsRepeater)
{
    /// <summary>Parses a <c>12E2</c>/<c>15E2</c> telemetry frame, or returns <c>null</c> if unrecognized.</summary>
    public static TelemetryFrameInfo? TryParse(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 2 || (payload[0], payload[1]) is not ((0x12, 0xE2) or (0x15, 0xE2)))
            return null;
        var (header, hop, isRepeater) = ParseCommon(payload);
        string? motionFlags = null;
        int? closedPercent = null;
        int? tiltDegrees = null;
        if (payload.Length == 21)
        {
            motionFlags = payload[18].ToString("X2");
            closedPercent = payload[19];
            tiltDegrees = payload[20];
        }
        return new TelemetryFrameInfo(header, hop, isRepeater, motionFlags, closedPercent, tiltDegrees);
    }
}

/// <summary>Parsed handheld remote frame (<c>12C1</c> original, <c>15C1</c> repeater).</summary>
public sealed record RemoteFrameInfo(
    string? HeaderHex,
    int? Hop,
    bool? IsRepeater)
    : ArcPulse2FrameInfo(HeaderHex, Hop, IsRepeater)
{
    /// <summary>Parses a <c>12C1</c>/<c>15C1</c> remote frame, or returns <c>null</c> if unrecognized.</summary>
    public static RemoteFrameInfo? TryParse(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 2 || (payload[0], payload[1]) is not ((0x12, 0xC1) or (0x15, 0xC1)))
            return null;
        var (header, hop, isRepeater) = ParseCommon(payload);
        return new RemoteFrameInfo(header, hop, isRepeater);
    }
}

/// <summary>Parsed clear motor status frame (<c>42D1</c> original, <c>45D1</c> repeater).</summary>
public sealed record StatusFrameInfo(
    string? HeaderHex,
    int? Hop,
    bool? IsRepeater,
    [property: JsonPropertyName("src_addr")] string? SrcAddr,
    [property: JsonPropertyName("dst_addr")] string? DstAddr,
    [property: JsonPropertyName("status_flags")] string? StatusFlags,
    [property: JsonPropertyName("status_byte")] int? StatusByte)
    : ArcPulse2FrameInfo(HeaderHex, Hop, IsRepeater)
{
    /// <summary>Parses a <c>42D1</c>/<c>45D1</c> status frame (&gt;=10 bytes), or returns <c>null</c> if unrecognized.</summary>
    public static StatusFrameInfo? TryParse(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 10 || (payload[0], payload[1]) is not ((0x42, 0xD1) or (0x45, 0xD1)))
            return null;
        var (header, hop, isRepeater) = ParseCommon(payload);
        string src = Convert.ToHexString(payload.Slice(2, 4));
        string dst = Convert.ToHexString(payload.Slice(6, 4));
        string? flags = payload.Length >= 13 ? Convert.ToHexString(payload.Slice(10, 3)) : null;
        int? statusByte = payload.Length >= 14 ? payload[13] : null;
        return new StatusFrameInfo(header, hop, isRepeater, src, dst, flags, statusByte);
    }
}

/// <summary>Parsed clear controller ACK frame (<c>42C1</c> original, <c>45C1</c> repeater).</summary>
public sealed record AckFrameInfo(
    string? HeaderHex,
    int? Hop,
    bool? IsRepeater,
    [property: JsonPropertyName("src_addr")] string? SrcAddr,
    [property: JsonPropertyName("dst_addr")] string? DstAddr,
    [property: JsonPropertyName("status_flags")] string? StatusFlags)
    : ArcPulse2FrameInfo(HeaderHex, Hop, IsRepeater)
{
    /// <summary>Parses a <c>42C1</c>/<c>45C1</c> ACK frame (&gt;=10 bytes), or returns <c>null</c> if unrecognized.</summary>
    public static AckFrameInfo? TryParse(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 10 || (payload[0], payload[1]) is not ((0x42, 0xC1) or (0x45, 0xC1)))
            return null;
        var (header, hop, isRepeater) = ParseCommon(payload);
        string src = Convert.ToHexString(payload.Slice(2, 4));
        string dst = Convert.ToHexString(payload.Slice(6, 4));
        string? flags = payload.Length >= 13 ? Convert.ToHexString(payload.Slice(10, 3)) : null;
        return new AckFrameInfo(header, hop, isRepeater, src, dst, flags);
    }
}

/// <summary>Fallback frame type capturing common header and hop fields for unrecognized payloads.</summary>
public sealed record UnknownFrameInfo(
    string? HeaderHex,
    int? Hop,
    bool? IsRepeater)
    : ArcPulse2FrameInfo(HeaderHex, Hop, IsRepeater)
{
    /// <summary>Builds an <see cref="UnknownFrameInfo"/> from any payload span.</summary>
    public static UnknownFrameInfo FromPayload(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 2)
            return new UnknownFrameInfo(null, null, null);
        var (header, hop, isRepeater) = ParseCommon(payload);
        return new UnknownFrameInfo(header, hop, isRepeater);
    }
}
