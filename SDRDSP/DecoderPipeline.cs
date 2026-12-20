using NWaves.Filters.Base;
using NWaves.Filters.Fda;
using NWaves.Signals;

namespace SDRDSP;

/// <summary>
/// Orchestrates the 12-stage offline and per-burst 2-GFSK decoding pipeline.
/// </summary>
public sealed class DecoderPipeline
{
    /// <summary>Forwards to <see cref="IqFileLoader.LoadCu8"/>.</summary>
    public static (float[] I, float[] Q, int ClipCount, float MaxAbs) LoadCu8(string path) =>
        IqFileLoader.LoadCu8(path);

    /// <summary>Forwards to <see cref="IqFileLoader.LoadCf32"/>.</summary>
    public static (float[] I, float[] Q, float MaxAbs) LoadCf32(string path) =>
        IqFileLoader.LoadCf32(path);

    /// <summary>Forwards to <see cref="PacketFramer.Crc16Ccitt"/>.</summary>
    public static ushort Crc16Ccitt(ReadOnlySpan<byte> data, ushort seed = 0xFFFF, ushort poly = 0x1021) =>
        PacketFramer.Crc16Ccitt(data, seed, poly);

    /// <summary>Runs DC blocking, translation, NWaves FIR LPF, decimation, segmentation, and per-burst decoding.</summary>
    public DecoderResult Process(float[] iSamples, float[] qSamples, DecoderOptions options, TextWriter? log = null)
    {
        if (iSamples.Length != qSamples.Length)
            throw new ArgumentException("I and Q sample arrays must have equal length.");
        options.Validate();

        double fs = options.SampleRate;
        double fsDec = fs / options.Decimation;
        int sps = (int)Math.Round(fsDec / options.SymbolRate);

        int n = iSamples.Length;
        float[] workI = iSamples;
        float[] workQ = qSamples;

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

        int taps = options.LpfTaps % 2 == 0 ? options.LpfTaps + 1 : options.LpfTaps;
        double normCutoff = Math.Clamp(options.LpfCutoffHz / fs, 1e-4, 0.499);
        double[] kernel = DesignFilter.FirWinLp(taps, normCutoff);
        log?.WriteLine($"[4/12] Apply FIR low-pass filter (NWaves FirWinLp, taps={taps}, cutoff={options.LpfCutoffHz / 1e3:F1} kHz)");

        var filtI = new FirFilter(kernel);
        var filtQ = new FirFilter(kernel);
        var sigI = filtI.ApplyTo(new DiscreteSignal((int)Math.Round(fs), workI));
        var sigQ = filtQ.ApplyTo(new DiscreteSignal((int)Math.Round(fs), workQ));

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

        var (bursts, noiseFloorDb) = BurstSegmenter.Segment(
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
            var burst = bursts[idx];
            int len = burst.End - burst.Start;
            var pkt = DecodeBurst(
                decI.AsSpan(burst.Start, len),
                decQ.AsSpan(burst.Start, len),
                idx,
                burst.Start,
                burst.PeakDb,
                burst.SnrDb,
                options,
                log);
            if (pkt is not null)
                packets.Add(pkt);
        }

        log?.WriteLine($"[7-12/12] Done: decoded {packets.Count}/{bursts.Count} burst(s).");
        return new DecoderResult(n, decCount, fsDec, sps, noiseFloorDb, bursts.Count, packets);
    }

    /// <summary>Demodulates, recovers timing, slices, frames, and parses a single decimated IQ burst.</summary>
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

        float[] fm = GfskDemodulator.Demodulate(decI, decQ, fsDec, options.DeviationHz);
        double cfoHz = GfskDemodulator.CenterCfo(fm, options.DeviationHz);
        float[] syms = GfskDemodulator.GardnerTimingRecovery(fm, sps, options.GardnerLoopBw);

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
            float p10 = GfskDemodulator.Percentile(fm, 0.10);
            float p50 = GfskDemodulator.Percentile(fm, 0.50);
            float p90 = GfskDemodulator.Percentile(fm, 0.90);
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

        var frame = PacketFramer.DecodeFrameFromBits(bits, expectedSync, options.MinPreambleBits);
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
        var frameInfo = (syncMatch || frame.CrcOk)
            ? ArcPulse2FrameInfo.Parse(frame.Payload)
            : UnknownFrameInfo.FromPayload(frame.Payload);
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
        float stepRe = (float)Math.Cos(dPhase);
        float stepIm = (float)Math.Sin(dPhase);
        float oscRe = 1f;
        float oscIm = 0f;
        int renorm = 0;

        for (int n = 0; n < iIn.Length; n++)
        {
            float xi = iIn[n];
            float xq = qIn[n];
            iOut[n] = xi * oscRe - xq * oscIm;
            qOut[n] = xi * oscIm + xq * oscRe;
            float nextRe = oscRe * stepRe - oscIm * stepIm;
            float nextIm = oscRe * stepIm + oscIm * stepRe;
            oscRe = nextRe;
            oscIm = nextIm;
            if (++renorm >= 4096)
            {
                float invMag = 1f / MathF.Sqrt(oscRe * oscRe + oscIm * oscIm);
                oscRe *= invMag;
                oscIm *= invMag;
                renorm = 0;
            }
        }

        return (iOut, qOut);
    }
}
