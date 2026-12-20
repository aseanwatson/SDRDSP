using System.Buffers.Binary;
using System.Text.Json.Serialization;
using NWaves.Filters.Base;
using NWaves.Filters.Fda;
using NWaves.Signals;

namespace SDRDSP;

public sealed record DecoderOptions
{
    public double SampleRate { get; init; } = Capture.SampleRate;
    public double OffsetHz { get; init; } = 0.0;
    public bool SkipDcAndTranslate { get; init; } = false;
    public float DcPole { get; init; } = 0.999f;
    public int LpfTaps { get; init; } = 129;
    public double LpfCutoffHz { get; init; } = 50_000.0;
    public int Decimation { get; init; } = 5;
    public double SymbolRate { get; init; } = 40_000.0;
    public double DeviationHz { get; init; } = 20_000.0;
    public double SmoothUs { get; init; } = 50.0;
    public double SnrOnDb { get; init; } = 15.0;
    public double SnrOffDb { get; init; } = 10.0;
    public double MinBurstMs { get; init; } = 0.5;
    public double PadMs { get; init; } = 0.2;
    public int MinPreambleBits { get; init; } = 16;
    public double GardnerLoopBw { get; init; } = 0.03;
    public string ExpectedSyncHex { get; init; } = "2DD42DD4";
    public bool Verbose { get; init; } = false;
}

public sealed record RfInfo(
    [property: JsonPropertyName("peak_rssi_db")] double PeakRssiDb,
    [property: JsonPropertyName("snr_db")] double SnrDb,
    [property: JsonPropertyName("cfo_hz")] double CfoHz,
    [property: JsonPropertyName("sample_count")] int SampleCount,
    [property: JsonPropertyName("sample_rate")] double SampleRate,
    [property: JsonPropertyName("preamble_bits")] int PreambleBits,
    [property: JsonPropertyName("polarity_inverted")] bool PolarityInverted);

public sealed record RawPacket(
    [property: JsonPropertyName("sync_word")] string SyncWord,
    [property: JsonPropertyName("sync_matches_expected")] bool SyncMatchesExpected,
    [property: JsonPropertyName("length_byte")] int LengthByte,
    [property: JsonPropertyName("payload_hex")] string PayloadHex,
    [property: JsonPropertyName("crc_hex")] string CrcHex,
    [property: JsonPropertyName("crc_ok")] bool CrcOk,
    [property: JsonPropertyName("raw_hex_after_preamble")] string RawHexAfterPreamble);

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
    public static ArcPulse2FrameInfo Parse(ReadOnlySpan<byte> payload) =>
        (ArcPulse2FrameInfo?)CommandFrameInfo.TryParse(payload)
        ?? (ArcPulse2FrameInfo?)TelemetryFrameInfo.TryParse(payload)
        ?? (ArcPulse2FrameInfo?)RemoteFrameInfo.TryParse(payload)
        ?? (ArcPulse2FrameInfo?)StatusFrameInfo.TryParse(payload)
        ?? (ArcPulse2FrameInfo?)AckFrameInfo.TryParse(payload)
        ?? UnknownFrameInfo.FromPayload(payload);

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

public sealed record CommandFrameInfo(
    string? HeaderHex,
    int? Hop,
    bool? IsRepeater,
    [property: JsonPropertyName("command_trailer")] string? CommandTrailer)
    : ArcPulse2FrameInfo(HeaderHex, Hop, IsRepeater)
{
    public static CommandFrameInfo? TryParse(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 2 || (payload[0], payload[1]) is not ((0x12, 0xE1) or (0x15, 0xE1)))
            return null;
        var (header, hop, isRepeater) = ParseCommon(payload);
        string? trailer = payload.Length == 17 ? Convert.ToHexString(payload.Slice(14, 3)) : null;
        return new CommandFrameInfo(header, hop, isRepeater, trailer);
    }
}

public sealed record TelemetryFrameInfo(
    string? HeaderHex,
    int? Hop,
    bool? IsRepeater,
    [property: JsonPropertyName("motion_flags")] string? MotionFlags,
    [property: JsonPropertyName("closed_percent")] int? ClosedPercent,
    [property: JsonPropertyName("tilt_degrees")] int? TiltDegrees)
    : ArcPulse2FrameInfo(HeaderHex, Hop, IsRepeater)
{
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

public sealed record RemoteFrameInfo(
    string? HeaderHex,
    int? Hop,
    bool? IsRepeater)
    : ArcPulse2FrameInfo(HeaderHex, Hop, IsRepeater)
{
    public static RemoteFrameInfo? TryParse(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 2 || (payload[0], payload[1]) is not ((0x12, 0xC1) or (0x15, 0xC1)))
            return null;
        var (header, hop, isRepeater) = ParseCommon(payload);
        return new RemoteFrameInfo(header, hop, isRepeater);
    }
}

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

public sealed record AckFrameInfo(
    string? HeaderHex,
    int? Hop,
    bool? IsRepeater,
    [property: JsonPropertyName("src_addr")] string? SrcAddr,
    [property: JsonPropertyName("dst_addr")] string? DstAddr,
    [property: JsonPropertyName("status_flags")] string? StatusFlags)
    : ArcPulse2FrameInfo(HeaderHex, Hop, IsRepeater)
{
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

public sealed record UnknownFrameInfo(
    string? HeaderHex,
    int? Hop,
    bool? IsRepeater)
    : ArcPulse2FrameInfo(HeaderHex, Hop, IsRepeater)
{
    public static UnknownFrameInfo FromPayload(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 2)
            return new UnknownFrameInfo(null, null, null);
        var (header, hop, isRepeater) = ParseCommon(payload);
        return new UnknownFrameInfo(header, hop, isRepeater);
    }
}

public sealed record DecodedPacket(
    [property: JsonPropertyName("burst_index")] int BurstIndex,
    [property: JsonPropertyName("start_sample")] long StartSample,
    [property: JsonPropertyName("rf")] RfInfo Rf,
    [property: JsonPropertyName("raw")] RawPacket Raw,
    [property: JsonPropertyName("frame")] ArcPulse2FrameInfo Frame);

public sealed record DecoderResult(
    int InputSamples,
    int DecimatedSamples,
    double DecimatedSampleRate,
    int SamplesPerSymbol,
    double NoiseFloorDb,
    int BurstCount,
    IReadOnlyList<DecodedPacket> Packets);

public sealed class DecoderPipeline
{
    public static (float[] I, float[] Q, int ClipCount, float MaxAbs) LoadCu8(string path)
    {
        byte[] raw = File.ReadAllBytes(path);
        int count = raw.Length / 2;
        float[] iArr = new float[count];
        float[] qArr = new float[count];
        int clips = 0;
        float maxAbs = 0f;

        for (int n = 0; n < count; n++)
        {
            byte bi = raw[n * 2];
            byte bq = raw[n * 2 + 1];
            if (bi is 0 or 255) clips++;
            if (bq is 0 or 255) clips++;
            float fi = (bi - 127.5f) / 127.5f;
            float fq = (bq - 127.5f) / 127.5f;
            iArr[n] = fi;
            qArr[n] = fq;
            float mag = MathF.Sqrt(fi * fi + fq * fq);
            if (mag > maxAbs) maxAbs = mag;
        }

        return (iArr, qArr, clips, maxAbs);
    }

    public static (float[] I, float[] Q, float MaxAbs) LoadCf32(string path)
    {
        byte[] raw = File.ReadAllBytes(path);
        int count = raw.Length / 8;
        float[] iArr = new float[count];
        float[] qArr = new float[count];
        float maxAbs = 0f;
        ReadOnlySpan<byte> span = raw;

        for (int n = 0; n < count; n++)
        {
            float fi = BinaryPrimitives.ReadSingleLittleEndian(span.Slice(n * 8, 4));
            float fq = BinaryPrimitives.ReadSingleLittleEndian(span.Slice(n * 8 + 4, 4));
            iArr[n] = fi;
            qArr[n] = fq;
            float mag = MathF.Sqrt(fi * fi + fq * fq);
            if (mag > maxAbs) maxAbs = mag;
        }

        return (iArr, qArr, maxAbs);
    }

    public DecoderResult Process(float[] iSamples, float[] qSamples, DecoderOptions options, TextWriter? log = null)
    {
        if (iSamples.Length != qSamples.Length)
            throw new ArgumentException("I and Q sample arrays must have equal length.");
        if (options.Decimation < 1)
            throw new ArgumentOutOfRangeException(nameof(options), "Decimation must be >= 1.");

        double fs = options.SampleRate;
        double fsDec = fs / options.Decimation;
        double spsExact = fsDec / options.SymbolRate;
        int sps = (int)Math.Round(spsExact);
        if (Math.Abs(spsExact - sps) > 1e-6 || sps < 2)
            throw new ArgumentException($"Decimated sample rate {fsDec} Hz must be an integer multiple (>=2) of symbol rate {options.SymbolRate} Hz.");

        byte[] expectedSync = Convert.FromHexString(options.ExpectedSyncHex);
        int n = iSamples.Length;

        float[] workI = iSamples;
        float[] workQ = qSamples;

        // Steps 2 & 3: DC blocker + complex frequency translation back to center
        if (!options.SkipDcAndTranslate)
        {
            log?.WriteLine($"[2/12] Remove DC spike (1st-order IIR DC blocker, pole={options.DcPole})");
            (workI, workQ) = ApplyDcBlocker(workI, workQ, options.DcPole);

            if (Math.Abs(options.OffsetHz) > 0.0)
            {
                log?.WriteLine($"[3/12] Translate back to center (shift={-options.OffsetHz / 1e3:+0.0;-0.0} kHz)");
                (workI, workQ) = TranslateFrequency(workI, workQ, -options.OffsetHz, fs);
            }
            else
            {
                log?.WriteLine("[3/12] Translate skipped (offset=0 Hz)");
            }
        }
        else
        {
            log?.WriteLine("[2-3/12] DC block and translation skipped (preprocessed CF32 input)");
        }

        // Step 4: FIR low-pass filter using NWaves DesignFilter.FirWinLp + FirFilter
        int taps = options.LpfTaps % 2 == 0 ? options.LpfTaps + 1 : options.LpfTaps;
        double normCutoff = Math.Clamp(options.LpfCutoffHz / fs, 1e-4, 0.499);
        double[] kernel = DesignFilter.FirWinLp(taps, normCutoff);
        log?.WriteLine($"[4/12] Apply FIR low-pass filter (NWaves FirWinLp, taps={taps}, cutoff={options.LpfCutoffHz / 1e3:F1} kHz)");

        var filtI = new FirFilter(kernel);
        var filtQ = new FirFilter(kernel);
        var sigI = filtI.ApplyTo(new DiscreteSignal((int)Math.Round(fs), workI));
        var sigQ = filtQ.ApplyTo(new DiscreteSignal((int)Math.Round(fs), workQ));

        // Step 5: Decimate
        int decCount = n / options.Decimation;
        float[] decI = new float[decCount];
        float[] decQ = new float[decCount];
        for (int k = 0; k < decCount; k++)
        {
            int src = k * options.Decimation;
            decI[k] = sigI.Samples[src];
            decQ[k] = sigQ.Samples[src];
        }
        log?.WriteLine($"[5/12] Decimate (factor={options.Decimation} -> {fsDec / 1e3:F1} kS/s, {sps} sps, {decCount:N0} samples)");

        // Step 6: RSSI-based segmentation
        var (bursts, noiseFloorDb) = SegmentBursts(
            decI,
            decQ,
            fsDec,
            options.SmoothUs,
            options.SnrOnDb,
            options.SnrOffDb,
            options.MinBurstMs,
            options.PadMs);
        log?.WriteLine($"[6/12] RSSI segmentation: noise_floor={noiseFloorDb:F1} dB, on=+{options.SnrOnDb:F1} dB, off=+{options.SnrOffDb:F1} dB -> {bursts.Count} burst(s)");

        var packets = new List<DecodedPacket>(bursts.Count);
        for (int idx = 0; idx < bursts.Count; idx++)
        {
            var (start, end, peakDb, snrDb) = bursts[idx];
            int len = end - start;
            var pkt = DecodeBurst(
                decI.AsSpan(start, len),
                decQ.AsSpan(start, len),
                idx,
                start,
                peakDb,
                snrDb,
                options,
                log);
            if (pkt is not null)
                packets.Add(pkt);
        }

        log?.WriteLine($"[7-12/12] Done: decoded {packets.Count}/{bursts.Count} burst(s).");
        return new DecoderResult(n, decCount, fsDec, sps, noiseFloorDb, bursts.Count, packets);
    }

    public DecodedPacket? DecodeBurst(
        ReadOnlySpan<float> decI,
        ReadOnlySpan<float> decQ,
        int burstIndex,
        long startSample,
        float peakDb,
        float snrDb,
        DecoderOptions options,
        TextWriter? log = null)
    {
        double fsDec = options.SampleRate / options.Decimation;
        int sps = (int)Math.Round(fsDec / options.SymbolRate);
        byte[] expectedSync = Convert.FromHexString(options.ExpectedSyncHex);
        int len = decI.Length;

        // Step 7: Quadrature discriminator FSK demod
        float[] fm = FskDemod(decI, decQ, fsDec, options.DeviationHz);

        // Midpoint CFO centering (robust against asymmetric bit distributions)
        float loTone = Percentile(fm, 0.05);
        float hiTone = Percentile(fm, 0.95);
        float fmCenter = 0.5f * (loTone + hiTone);
        double cfoHz = fmCenter * options.DeviationHz;
        for (int k = 0; k < fm.Length; k++)
            fm[k] -= fmCenter;

        // Step 8: Gardner symbol clock recovery
        float[] syms = GardnerTimingRecovery(fm, sps, options.GardnerLoopBw);

        // Step 9: Bit slicing
        byte[] bits = new byte[syms.Length];
        int ones = 0;
        for (int k = 0; k < syms.Length; k++)
        {
            if (syms[k] > 0f)
            {
                bits[k] = 1;
                ones++;
            }
        }

        if (options.Verbose)
        {
            float p10 = Percentile(fm, 0.10);
            float p50 = Percentile(fm, 0.50);
            float p90 = Percentile(fm, 0.90);
            double sumHi = 0, sumLo = 0;
            int cntHi = 0, cntLo = 0;
            for (int k = 0; k < syms.Length; k++)
            {
                if (syms[k] > 0f) { sumHi += syms[k]; cntHi++; }
                else { sumLo += syms[k]; cntLo++; }
            }
            double eyeHi = cntHi > 0 ? sumHi / cntHi : 0;
            double eyeLo = cntLo > 0 ? sumLo / cntLo : 0;
            double onesPct = bits.Length > 0 ? 100.0 * ones / bits.Length : 0;
            log?.WriteLine(
                $"    [check 7-9] Burst #{burstIndex}: FM p10/p50/p90={p10:+0.00;-0.00}/{p50:+0.00;-0.00}/{p90:+0.00;-0.00} | " +
                $"syms={syms.Length} (ratio={(double)len / Math.Max(1, syms.Length):F2} vs sps={sps}) " +
                $"eye={eyeLo:+0.00;-0.00}/{eyeHi:+0.00;-0.00} | ones={onesPct:F1}%");
        }

        // Steps 10-12: Preamble detect, sync word decode, payload decode
        var frame = DecodeFrameFromBits(bits, expectedSync, options.MinPreambleBits);
        if (frame is null)
        {
            log?.WriteLine(
                $"  Burst #{burstIndex}: sample={startSample} count={len} @{fsDec:F0}Hz " +
                $"SNR={snrDb:F1} dB CFO={cfoHz:+0;-0} Hz syms={syms.Length} -> no preamble");
            return null;
        }

        string syncHex = Convert.ToHexString(frame.SyncBytes);
        bool syncMatch = frame.SyncBytes.AsSpan().SequenceEqual(expectedSync);
        var rf = new RfInfo(
            PeakRssiDb: Math.Round(peakDb, 2),
            SnrDb: Math.Round(snrDb, 2),
            CfoHz: Math.Round(cfoHz, 1),
            SampleCount: len,
            SampleRate: fsDec,
            PreambleBits: frame.PreambleBits,
            PolarityInverted: frame.Inverted);
        var raw = new RawPacket(
            SyncWord: syncHex,
            SyncMatchesExpected: syncMatch,
            LengthByte: frame.LengthByte,
            PayloadHex: Convert.ToHexString(frame.Payload),
            CrcHex: Convert.ToHexString(frame.CrcBytes),
            CrcOk: frame.CrcOk,
            RawHexAfterPreamble: Convert.ToHexString(frame.RawAfter));
        var frameInfo = ArcPulse2FrameInfo.Parse(frame.Payload);
        var pkt = new DecodedPacket(burstIndex, startSample, rf, raw, frameInfo);

        log?.WriteLine(
            $"  Burst #{burstIndex}: sample={pkt.StartSample} count={rf.SampleCount} @{rf.SampleRate:F0}Hz " +
            $"SNR={rf.SnrDb:F1} dB CFO={rf.CfoHz:+0;-0} Hz pre={rf.PreambleBits}b " +
            $"inv={(rf.PolarityInverted ? 1 : 0)} SYNC={raw.SyncWord}{(raw.SyncMatchesExpected ? "*" : "")} " +
            $"LEN={raw.LengthByte} PAYLOAD={raw.PayloadHex} " +
            $"CRC={raw.CrcHex}({(raw.CrcOk ? "OK" : "FAIL")})");
        return pkt;
    }

    private static (float[] I, float[] Q) ApplyDcBlocker(float[] iIn, float[] qIn, float pole)
    {
        float[] iOut = new float[iIn.Length];
        float[] qOut = new float[qIn.Length];
        float prevI = 0f, prevQ = 0f, filtI = 0f, filtQ = 0f;

        for (int n = 0; n < iIn.Length; n++)
        {
            float xi = iIn[n];
            float xq = qIn[n];
            filtI = xi - prevI + pole * filtI;
            filtQ = xq - prevQ + pole * filtQ;
            prevI = xi;
            prevQ = xq;
            iOut[n] = filtI;
            qOut[n] = filtQ;
        }

        return (iOut, qOut);
    }

    private static (float[] I, float[] Q) TranslateFrequency(float[] iIn, float[] qIn, double shiftHz, double sampleRate)
    {
        float[] iOut = new float[iIn.Length];
        float[] qOut = new float[qIn.Length];
        double dPhase = 2.0 * Math.PI * shiftHz / sampleRate;
        double phase = 0.0;
        const double TwoPi = 2.0 * Math.PI;

        for (int n = 0; n < iIn.Length; n++)
        {
            float c = (float)Math.Cos(phase);
            float s = (float)Math.Sin(phase);
            float xi = iIn[n];
            float xq = qIn[n];
            iOut[n] = xi * c - xq * s;
            qOut[n] = xi * s + xq * c;
            phase += dPhase;
            if (phase >= TwoPi) phase -= TwoPi;
            else if (phase <= -TwoPi) phase += TwoPi;
        }

        return (iOut, qOut);
    }

    private static (List<(int Start, int End, float PeakDb, float SnrDb)> Bursts, double NoiseFloorDb) SegmentBursts(
        float[] iArr,
        float[] qArr,
        double sampleRate,
        double smoothUs,
        double snrOnDb,
        double snrOffDb,
        double minBurstMs,
        double padMs)
    {
        int n = iArr.Length;
        int win = Math.Max(1, (int)Math.Round(sampleRate * smoothUs * 1e-6));
        float[] rssiDb = new float[n];

        double sum = 0.0;
        for (int k = 0; k < n; k++)
        {
            double p = iArr[k] * (double)iArr[k] + qArr[k] * (double)qArr[k];
            sum += p;
            if (k >= win)
            {
                int old = k - win;
                sum -= iArr[old] * (double)iArr[old] + qArr[old] * (double)qArr[old];
            }
            int denom = Math.Min(k + 1, win);
            double avg = Math.Max(sum / denom, 1e-12);
            rssiDb[k] = (float)(10.0 * Math.Log10(avg));
        }

        double noiseFloorDb = Percentile(rssiDb, 0.20);
        double threshOn = noiseFloorDb + snrOnDb;
        double threshOff = noiseFloorDb + snrOffDb;
        int minSamples = Math.Max(1, (int)Math.Round(sampleRate * minBurstMs * 1e-3));
        int padSamples = Math.Max(0, (int)Math.Round(sampleRate * padMs * 1e-3));

        var bursts = new List<(int, int, float, float)>();
        bool inBurst = false;
        int start = 0;
        float peak = float.NegativeInfinity;

        for (int k = 0; k < n; k++)
        {
            float v = rssiDb[k];
            if (!inBurst)
            {
                if (v >= threshOn)
                {
                    inBurst = true;
                    start = k;
                    peak = v;
                }
            }
            else
            {
                if (v > peak) peak = v;
                if (v < threshOff)
                {
                    inBurst = false;
                    if (k - start >= minSamples)
                    {
                        int ps = Math.Max(0, start - padSamples);
                        int pe = Math.Min(n, k + padSamples);
                        bursts.Add((ps, pe, peak, (float)(peak - noiseFloorDb)));
                    }
                }
            }
        }

        if (inBurst && n - start >= minSamples)
        {
            int ps = Math.Max(0, start - padSamples);
            bursts.Add((ps, n, peak, (float)(peak - noiseFloorDb)));
        }

        return (bursts, noiseFloorDb);
    }

    private static float[] FskDemod(ReadOnlySpan<float> iArr, ReadOnlySpan<float> qArr, double sampleRate, double deviationHz)
    {
        float[] fm = new float[iArr.Length];
        if (iArr.Length == 0)
            return fm;

        float scale = (float)(sampleRate / (2.0 * Math.PI * deviationHz));
        float prevI = iArr[0];
        float prevQ = qArr[0];
        for (int n = 1; n < iArr.Length; n++)
        {
            float ci = iArr[n];
            float cq = qArr[n];
            float re = ci * prevI + cq * prevQ;
            float im = cq * prevI - ci * prevQ;
            fm[n] = MathF.Atan2(im, re) * scale;
            prevI = ci;
            prevQ = cq;
        }
        return fm;
    }

    private static float[] GardnerTimingRecovery(float[] samples, int sps, double loopBw)
    {
        if (samples.Length < sps * 2)
            return [];

        double damping = Math.Sqrt(0.5);
        double denom = 1.0 + 2.0 * damping * loopBw + loopBw * loopBw;
        double kp = (4.0 * damping * loopBw) / denom;
        double ki = (4.0 * loopBw * loopBw) / denom;

        double omegaNom = sps;
        double omega = omegaNom;
        double omegaMin = omegaNom * 0.90;
        double omegaMax = omegaNom * 1.10;
        double mu = 0.0;

        var output = new List<float>(samples.Length / sps + 4);
        int idx = sps;
        float prevSym = InterpolateLinear(samples, idx - omegaNom);

        while (idx < samples.Length - 2)
        {
            double samplePos = idx + mu;
            if (samplePos < 0 || samplePos >= samples.Length - 1)
                break;

            float sym = InterpolateLinear(samples, samplePos);
            double midPos = samplePos - 0.5 * omega;
            float mid = midPos >= 0 && midPos < samples.Length - 1
                ? InterpolateLinear(samples, midPos)
                : 0.5f * (sym + prevSym);

            // Gardner timing error detector (positive error means sampling too early/late depending on sign)
            double error = (prevSym - sym) * mid;
            error = Math.Clamp(error, -2.0, 2.0);

            omega += ki * error;
            omega = Math.Clamp(omega, omegaMin, omegaMax);
            mu += omega + kp * error;

            int step = (int)Math.Floor(mu);
            mu -= step;
            idx += step;

            output.Add(sym);
            prevSym = sym;
        }

        return [.. output];
    }

    private static float InterpolateLinear(float[] x, double pos)
    {
        int i = (int)Math.Floor(pos);
        if (i <= 0) return x[0];
        if (i >= x.Length - 1) return x[^1];
        float frac = (float)(pos - i);
        return x[i] + frac * (x[i + 1] - x[i]);
    }

    private static float Percentile(float[] data, double p)
    {
        if (data.Length == 0)
            return 0f;
        float[] copy = (float[])data.Clone();
        Array.Sort(copy);
        double rank = Math.Clamp(p, 0.0, 1.0) * (copy.Length - 1);
        int lo = (int)Math.Floor(rank);
        int hi = Math.Min(copy.Length - 1, lo + 1);
        float frac = (float)(rank - lo);
        return copy[lo] + frac * (copy[hi] - copy[lo]);
    }

    private sealed record FrameResult(
        int PreambleBits,
        bool Inverted,
        byte[] SyncBytes,
        int LengthByte,
        byte[] Payload,
        byte[] CrcBytes,
        bool CrcOk,
        byte[] RawAfter);

    private static (int Start, int End)? FindPreambleEnd(byte[] bits, int minPreambleBits)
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

    private static FrameResult? DecodeFrameFromBits(byte[] bits, byte[] expectedSync, int minPreambleBits)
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
                    ushort calc = Crc16Ccitt(rawAfter.AsSpan(0, 1 + pktLen));
                    ushort rxBe = BinaryPrimitives.ReadUInt16BigEndian(crcBytes);
                    ushort rxLe = BinaryPrimitives.ReadUInt16LittleEndian(crcBytes);
                    crcOk = calc == rxBe || calc == rxLe;
                }
                int sliceLen = Math.Min(rawAfter.Length, 1 + pktLen + 2);
                return new FrameResult(preLen, inverted, syncBytes, pktLen, payload, crcBytes, crcOk, rawAfter.AsSpan(0, sliceLen).ToArray());
            }

            return new FrameResult(preLen, inverted, syncBytes, pktLen, [], [], false, rawAfter.AsSpan(0, Math.Min(16, rawAfter.Length)).ToArray());
        }

        byte[] invBits = new byte[bits.Length];
        for (int i = 0; i < bits.Length; i++)
            invBits[i] = (byte)(1 - bits[i]);

        for (int inv = 0; inv < 2; inv++)
        {
            byte[] arr = inv == 0 ? bits : invBits;
            for (int pos = searchStart; pos <= searchEnd; pos++)
            {
                if (BitsToBytes(arr, pos, syncLenBits).AsSpan().SequenceEqual(expectedSync))
                    return ExtractAt(pos, arr, inv == 1);
            }
        }

        // Do not filter on sync word: record whatever follows the preamble.
        return ExtractAt(preEnd, bits, false);
    }

    private static byte[] BitsToBytes(byte[] bits, int offset, int bitCount)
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

    public static ushort Crc16Ccitt(ReadOnlySpan<byte> data, ushort seed = 0xFFFF, ushort poly = 0x1021)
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
}
