using System.Text.Json.Serialization;

namespace SDRDSP;

/// <summary>
/// Configuration parameters for the offline and live 2-GFSK decoding pipeline.
/// </summary>
public sealed record DecoderOptions
{
    /// <summary>Input complex sample rate in Hz.</summary>
    public double SampleRate { get; init; } = Capture.SampleRate;
    /// <summary>Frequency offset in Hz between the tuned center and the target signal.</summary>
    public double OffsetHz { get; init; } = 0.0;
    /// <summary>Skips DC blocking and frequency translation (for preprocessed CF32 captures).</summary>
    public bool SkipDcAndTranslate { get; init; } = false;
    /// <summary>Feedback pole for the first-order IIR DC blocker (<c>0 &lt; pole &lt; 1</c>).</summary>
    public float DcPole { get; init; } = 0.999f;
    /// <summary>Tap count for the FIR channel low-pass filter (rounded up to odd if even).</summary>
    public int LpfTaps { get; init; } = 129;
    /// <summary>Low-pass filter cutoff frequency in Hz.</summary>
    public double LpfCutoffHz { get; init; } = 50_000.0;
    /// <summary>Integer decimation factor applied after channel filtering.</summary>
    public int Decimation { get; init; } = 5;
    /// <summary>2-GFSK symbol/bit rate in symbols per second.</summary>
    public double SymbolRate { get; init; } = 40_000.0;
    /// <summary>Peak FSK frequency deviation in Hz.</summary>
    public double DeviationHz { get; init; } = 20_000.0;
    /// <summary>Moving-average smoothing window for RSSI power estimation, in microseconds.</summary>
    public double SmoothUs { get; init; } = 50.0;
    /// <summary>Burst start threshold above the estimated noise floor, in dB.</summary>
    public double SnrOnDb { get; init; } = 15.0;
    /// <summary>Burst end hysteresis threshold above the estimated noise floor, in dB.</summary>
    public double SnrOffDb { get; init; } = 10.0;
    /// <summary>Minimum duration in milliseconds for a candidate burst to be retained.</summary>
    public double MinBurstMs { get; init; } = 0.5;
    /// <summary>Pre- and post-burst padding duration in milliseconds.</summary>
    public double PadMs { get; init; } = 0.2;
    /// <summary>Minimum run length of alternating bits required to recognize a preamble.</summary>
    public int MinPreambleBits { get; init; } = 16;
    /// <summary>Normalized loop bandwidth for the Gardner symbol timing recovery loop.</summary>
    public double GardnerLoopBw { get; init; } = 0.03;
    /// <summary>Expected on-air sync word in uppercase hex (used for alignment/flagging, not filtering).</summary>
    public string ExpectedSyncHex { get; init; } = "2DD42DD4";
    /// <summary>Emits per-burst demodulation, symbol sync, and eye-opening diagnostics to the log writer.</summary>
    public bool Verbose { get; init; } = false;

    /// <summary>Validates option bounds and throws <see cref="ArgumentOutOfRangeException"/> or <see cref="ArgumentException"/> on invalid values.</summary>
    public void Validate()
    {
        if (SampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(SampleRate), "SampleRate must be > 0.");
        if (Decimation < 1)
            throw new ArgumentOutOfRangeException(nameof(Decimation), "Decimation must be >= 1.");
        if (SymbolRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(SymbolRate), "SymbolRate must be > 0.");
        if (DeviationHz <= 0)
            throw new ArgumentOutOfRangeException(nameof(DeviationHz), "DeviationHz must be > 0.");
        if (DcPole is <= 0f or >= 1f)
            throw new ArgumentOutOfRangeException(nameof(DcPole), "DcPole must be strictly between 0 and 1.");
        if (LpfCutoffHz <= 0 || LpfCutoffHz >= SampleRate * 0.5)
            throw new ArgumentOutOfRangeException(nameof(LpfCutoffHz), "LpfCutoffHz must be between 0 and Nyquist (SampleRate / 2).");
        if (SnrOffDb > SnrOnDb)
            throw new ArgumentException("SnrOffDb must be <= SnrOnDb.");
        double fsDec = SampleRate / Decimation;
        double spsExact = fsDec / SymbolRate;
        int sps = (int)Math.Round(spsExact);
        if (Math.Abs(spsExact - sps) > 1e-6 || sps < 2)
            throw new ArgumentException($"Decimated sample rate {fsDec} Hz must be an integer multiple (>=2) of symbol rate {SymbolRate} Hz.");
    }
}

/// <summary>
/// Per-burst RF and timing metadata measured at the decimated sample rate.
/// </summary>
public sealed record RfInfo(
    [property: JsonPropertyName("peak_rssi_db")] double PeakRssiDb,
    [property: JsonPropertyName("snr_db")] double SnrDb,
    [property: JsonPropertyName("cfo_hz")] double CfoHz,
    [property: JsonPropertyName("sample_count")] int SampleCount,
    [property: JsonPropertyName("sample_rate")] double SampleRate,
    [property: JsonPropertyName("preamble_bits")] int PreambleBits,
    [property: JsonPropertyName("polarity_inverted")] bool PolarityInverted);

/// <summary>
/// Framed byte-level packet extracted from the sliced bit stream prior to protocol interpretation.
/// </summary>
public sealed record RawPacket(
    [property: JsonPropertyName("sync_word")] string SyncWord,
    [property: JsonPropertyName("sync_matches_expected")] bool SyncMatchesExpected,
    [property: JsonPropertyName("length_byte")] int LengthByte,
    [property: JsonPropertyName("payload_hex")] string PayloadHex,
    [property: JsonPropertyName("crc_hex")] string CrcHex,
    [property: JsonPropertyName("crc_ok")] bool CrcOk,
    [property: JsonPropertyName("raw_hex_after_preamble")] string RawHexAfterPreamble);

/// <summary>
/// Complete decoded burst combining RF metadata, raw packet bytes, and parsed ARC Pulse2 frame fields.
/// </summary>
public sealed record DecodedPacket(
    [property: JsonPropertyName("burst_index")] int BurstIndex,
    [property: JsonPropertyName("start_sample")] long StartSample,
    [property: JsonPropertyName("rf")] RfInfo Rf,
    [property: JsonPropertyName("raw")] RawPacket Raw,
    [property: JsonPropertyName("frame")] ArcPulse2FrameInfo Frame);

/// <summary>
/// Summary output returned by <see cref="DecoderPipeline.Process"/> for an offline capture.
/// </summary>
public sealed record DecoderResult(
    int InputSamples,
    int DecimatedSamples,
    double DecimatedSampleRate,
    int SamplesPerSymbol,
    double NoiseFloorDb,
    int BurstCount,
    IReadOnlyList<DecodedPacket> Packets);
