using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using NWaves.Filters.Base;
using NWaves.Filters.Fda;
using RtlSdrManager;
using RtlSdrManager.Modes;

namespace SDRDSP;

public sealed record SurveyOptions
{
    public string OutputDirectory { get; init; } = "survey";
    public string JsonlPath { get; init; } = "survey.jsonl";
    public int CenterFrequencyHz { get; init; } = Capture.CenterFrequency;
    public int SampleRate { get; init; } = 1_600_000;
    public int OffsetHz { get; init; } = 250_000;
    public double? GainDb { get; init; } = 30.0;
    public int FrequencyCorrectionPpm { get; init; } = 0;
    public double MaxBurstMs { get; init; } = 500.0;
    public double DurationSeconds { get; init; } = 0.0; // 0 = run continuously until cancelled
    public DecoderOptions Decoder { get; init; } = new()
    {
        SampleRate = 1_600_000,
        OffsetHz = 250_000,
        Decimation = 5,
        SymbolRate = 40_000,
        DeviationHz = 20_000,
        LpfCutoffHz = 50_000,
        LpfTaps = 129,
        SnrOnDb = 15.0,
        SnrOffDb = 10.0,
        MinBurstMs = 0.5,
        PadMs = 0.5,
        ExpectedSyncHex = "2DD42DD4",
    };
}

public sealed record SurveyRecord(
    [property: JsonPropertyName("timestamp")] string TimestampUtc,
    [property: JsonPropertyName("cu8_file")] string Cu8File,
    [property: JsonPropertyName("sync_word")] string? SyncWord,
    [property: JsonPropertyName("payload")] string? PayloadHex,
    [property: JsonPropertyName("header_hex")] string? HeaderHex,
    [property: JsonPropertyName("frame_type")] string? FrameType,
    [property: JsonPropertyName("hop")] int? Hop,
    [property: JsonPropertyName("is_repeater")] bool? IsRepeater,
    [property: JsonPropertyName("src_addr")] string? SrcAddr,
    [property: JsonPropertyName("dst_addr")] string? DstAddr,
    [property: JsonPropertyName("status_flags")] string? StatusFlags,
    [property: JsonPropertyName("status_byte")] int? StatusByte,
    [property: JsonPropertyName("command_trailer")] string? CommandTrailer,
    [property: JsonPropertyName("rssi_db")] double RssiDb,
    [property: JsonPropertyName("snr_db")] double SnrDb,
    [property: JsonPropertyName("duration_ms")] double DurationMs,
    [property: JsonPropertyName("cfo_hz")] double? CfoHz,
    [property: JsonPropertyName("preamble_bits")] int? PreambleBits,
    [property: JsonPropertyName("length_byte")] int? LengthByte,
    [property: JsonPropertyName("crc_hex")] string? CrcHex,
    [property: JsonPropertyName("crc_ok")] bool? CrcOk,
    [property: JsonPropertyName("sample_rate")] int SampleRate,
    [property: JsonPropertyName("tune_freq_hz")] int TuneFrequencyHz,
    [property: JsonPropertyName("target_freq_hz")] int TargetFrequencyHz);

public sealed record SurveySummary(int BurstsSaved, int PacketsDecoded, double ElapsedSeconds);

/// <summary>
/// Streaming RF survey engine: captures off-center CU8 from RTL-SDR via RtlSdrManager,
/// runs DC-block + translate + NWaves FIR LPF + decimate + RSSI hysteresis detection,
/// saves each burst's raw CU8 segment, decodes it, and flushes a JSONL record immediately.
/// </summary>
public sealed class SurveyStreamProcessor : IDisposable
{
    private readonly SurveyOptions _options;
    private readonly DecoderPipeline _decoder = new();
    private readonly TextWriter? _log;
    private readonly StreamWriter _jsonl;
    private readonly double _fsDec;
    private readonly int _decim;
    private readonly int _minDecSamples;
    private readonly int _maxDecSamples;
    private readonly int _postPadDecSamples;
    private readonly double _dPhase;

    // Streaming DSP state
    private float _prevI;
    private float _prevQ;
    private float _filtI;
    private float _filtQ;
    private float _oscRe = 1f;
    private float _oscIm;
    private readonly float _oscStepRe;
    private readonly float _oscStepIm;
    private int _oscRenormCount;
    private readonly float[] _lpfKernel;
    private readonly float[] _lpfRingI;
    private readonly float[] _lpfRingQ;
    private int _lpfPos;
    private int _decimPhase;

    // Sliding-window RSSI state (at decimated rate)
    private readonly float[] _pwrWindow;
    private int _pwrIdx;
    private int _pwrCount;
    private double _pwrSum;
    private double _noiseFloorPower = 1e-4;
    private bool _noiseInitialized;
    private int _noiseSamplesSeen;

    // Raw CU8 pre-trigger ring buffer (bytes, 2 bytes per complex sample)
    private readonly byte[] _preRing;
    private int _preWritePos;
    private int _preCount;

    // Active burst state
    private bool _inBurst;
    private int _belowOffCount;
    private float _burstPeakDb;
    private double _burstNoiseFloorDb;
    private DateTimeOffset _burstStartUtc;
    private readonly List<float> _burstDecI = new(4096);
    private readonly List<float> _burstDecQ = new(4096);
    private readonly MemoryStream _burstCu8 = new(65536);

    public int BurstsSaved { get; private set; }
    public int PacketsDecoded { get; private set; }

    public SurveyStreamProcessor(SurveyOptions options, TextWriter? log = null)
    {
        _options = options;
        _log = log;
        Directory.CreateDirectory(options.OutputDirectory);

        string? jsonlDir = Path.GetDirectoryName(Path.GetFullPath(options.JsonlPath));
        if (!string.IsNullOrEmpty(jsonlDir))
            Directory.CreateDirectory(jsonlDir);

        _jsonl = new StreamWriter(new FileStream(options.JsonlPath, FileMode.Append, FileAccess.Write, FileShare.Read))
        {
            AutoFlush = true
        };

        _decim = options.Decoder.Decimation;
        _fsDec = options.SampleRate / (double)_decim;
        _minDecSamples = Math.Max(1, (int)Math.Round(_fsDec * options.Decoder.MinBurstMs * 1e-3));
        _maxDecSamples = Math.Max(_minDecSamples, (int)Math.Round(_fsDec * options.MaxBurstMs * 1e-3));
        _postPadDecSamples = Math.Max(1, (int)Math.Round(_fsDec * options.Decoder.PadMs * 1e-3));
        _dPhase = -2.0 * Math.PI * options.OffsetHz / options.SampleRate;
        _oscStepRe = (float)Math.Cos(_dPhase);
        _oscStepIm = (float)Math.Sin(_dPhase);

        int taps = options.Decoder.LpfTaps % 2 == 0 ? options.Decoder.LpfTaps + 1 : options.Decoder.LpfTaps;
        double normCutoff = Math.Clamp(options.Decoder.LpfCutoffHz / options.SampleRate, 1e-4, 0.499);
        double[] kernel = DesignFilter.FirWinLp(taps, normCutoff);
        _lpfKernel = new float[kernel.Length];
        for (int i = 0; i < kernel.Length; i++)
            _lpfKernel[i] = (float)kernel[i];
        _lpfRingI = new float[kernel.Length];
        _lpfRingQ = new float[kernel.Length];

        int rssiWin = Math.Max(1, (int)Math.Round(_fsDec * options.Decoder.SmoothUs * 1e-6));
        _pwrWindow = new float[rssiWin];

        int preSamples = Math.Max(_decim, (int)Math.Round(options.SampleRate * options.Decoder.PadMs * 1e-3));
        _preRing = new byte[preSamples * 2];
    }

    public void ProcessCu8Block(ReadOnlySpan<byte> rawCu8, DateTimeOffset blockTimestampUtc)
    {
        if (rawCu8.Length < 2)
            return;

        int pairCount = rawCu8.Length / 2;
        float pole = _options.Decoder.DcPole;
        float[] kernel = _lpfKernel;
        int kLen = kernel.Length;
        float[] ringI = _lpfRingI;
        float[] ringQ = _lpfRingQ;
        int lpfPos = _lpfPos;
        float oscRe = _oscRe;
        float oscIm = _oscIm;
        float stepRe = _oscStepRe;
        float stepIm = _oscStepIm;
        int renorm = _oscRenormCount;

        for (int s = 0; s < pairCount; s++)
        {
            byte bi = rawCu8[s * 2];
            byte bq = rawCu8[s * 2 + 1];

            if (_inBurst)
            {
                _burstCu8.WriteByte(bi);
                _burstCu8.WriteByte(bq);
            }
            else
            {
                _preRing[_preWritePos] = bi;
                _preRing[_preWritePos + 1] = bq;
                _preWritePos += 2;
                if (_preWritePos >= _preRing.Length)
                    _preWritePos = 0;
                if (_preCount < _preRing.Length)
                    _preCount += 2;
            }

            float xi = (bi - 127.5f) / 127.5f;
            float xq = (bq - 127.5f) / 127.5f;

            // Step 2: DC blocker
            _filtI = xi - _prevI + pole * _filtI;
            _filtQ = xq - _prevQ + pole * _filtQ;
            _prevI = xi;
            _prevQ = xq;

            // Step 3: Translate back to center (complex phasor recurrence)
            float ti = _filtI * oscRe - _filtQ * oscIm;
            float tq = _filtI * oscIm + _filtQ * oscRe;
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

            // Step 4: Store sample in FIR delay line (only compute dot product on decimated output!)
            ringI[lpfPos] = ti;
            ringQ[lpfPos] = tq;
            lpfPos++;
            if (lpfPos >= kLen)
                lpfPos = 0;

            // Step 5: Polyphase decimate — only compute the FIR dot product every _decim samples (5x speedup!)
            _decimPhase++;
            if (_decimPhase < _decim)
                continue;
            _decimPhase = 0;

            float fi = 0f;
            float fq = 0f;
            int idx = lpfPos - 1;
            if (idx < 0) idx = kLen - 1;
            for (int k = 0; k < kLen; k++)
            {
                float h = kernel[k];
                fi += ringI[idx] * h;
                fq += ringQ[idx] * h;
                if (--idx < 0) idx = kLen - 1;
            }

            // Step 6: Sliding-window RSSI + hysteresis segmentation
            float pwr = fi * fi + fq * fq;
            if (_pwrCount < _pwrWindow.Length)
            {
                _pwrWindow[_pwrIdx] = pwr;
                _pwrSum += pwr;
                _pwrCount++;
            }
            else
            {
                _pwrSum += pwr - _pwrWindow[_pwrIdx];
                _pwrWindow[_pwrIdx] = pwr;
            }
            _pwrIdx = (_pwrIdx + 1) % _pwrWindow.Length;

            double avgPwr = Math.Max(_pwrSum / _pwrCount, 1e-12);
            float rssiDb = (float)(10.0 * Math.Log10(avgPwr));

            // Warm up & slowly adapt noise floor on non-burst samples
            if (!_noiseInitialized)
            {
                _noiseSamplesSeen++;
                if (_noiseSamplesSeen == 1)
                    _noiseFloorPower = avgPwr;
                else
                    _noiseFloorPower += (avgPwr - _noiseFloorPower) * 0.05;

                // Wait ~5 ms before arming burst trigger
                if (_noiseSamplesSeen >= Math.Max(16, (int)(_fsDec * 0.005)))
                    _noiseInitialized = true;
                continue;
            }

            double noiseDb = 10.0 * Math.Log10(Math.Max(_noiseFloorPower, 1e-12));
            double threshOn = noiseDb + _options.Decoder.SnrOnDb;
            double threshOff = noiseDb + _options.Decoder.SnrOffDb;

            if (!_inBurst)
            {
                if (rssiDb >= threshOn)
                {
                    _inBurst = true;
                    _belowOffCount = 0;
                    _burstPeakDb = rssiDb;
                    _burstNoiseFloorDb = noiseDb;
                    _burstStartUtc = blockTimestampUtc.AddSeconds((s - pairCount) / (double)_options.SampleRate);
                    _burstDecI.Clear();
                    _burstDecQ.Clear();
                    _burstCu8.SetLength(0);
                    CopyPreRingToBurst();
                    _burstDecI.Add(fi);
                    _burstDecQ.Add(fq);
                }
                else
                {
                    // Very slow upward/downward tracking of background noise floor
                    double alpha = avgPwr < _noiseFloorPower ? 0.002 : 0.0002;
                    _noiseFloorPower += (avgPwr - _noiseFloorPower) * alpha;
                }
            }
            else
            {
                _burstDecI.Add(fi);
                _burstDecQ.Add(fq);
                if (rssiDb > _burstPeakDb)
                    _burstPeakDb = rssiDb;

                if (rssiDb < threshOff)
                    _belowOffCount++;
                else
                    _belowOffCount = 0;

                if (_belowOffCount >= _postPadDecSamples || _burstDecI.Count >= _maxDecSamples)
                {
                    FinalizeBurst();
                }
            }
        }

        _lpfPos = lpfPos;
        _oscRe = oscRe;
        _oscIm = oscIm;
        _oscRenormCount = renorm;
    }

    public void Flush()
    {
        if (_inBurst)
            FinalizeBurst();
        _jsonl.Flush();
    }

    private void CopyPreRingToBurst()
    {
        if (_preCount == 0)
            return;
        if (_preCount < _preRing.Length)
        {
            _burstCu8.Write(_preRing, 0, _preCount);
        }
        else
        {
            int tail = _preRing.Length - _preWritePos;
            _burstCu8.Write(_preRing, _preWritePos, tail);
            if (_preWritePos > 0)
                _burstCu8.Write(_preRing, 0, _preWritePos);
        }
        _preWritePos = 0;
        _preCount = 0;
    }

    private void FinalizeBurst()
    {
        _inBurst = false;
        int decCount = _burstDecI.Count;
        if (decCount < _minDecSamples)
        {
            _burstDecI.Clear();
            _burstDecQ.Clear();
            _burstCu8.SetLength(0);
            return;
        }

        BurstsSaved++;
        int seq = BurstsSaved;
        string fileName = $"burst_{seq:D6}_{_burstStartUtc:yyyyMMdd_HHmmssfff}.cu8";
        string fullPath = Path.Combine(_options.OutputDirectory, fileName);
        File.WriteAllBytes(fullPath, _burstCu8.ToArray());

        double snrDb = _burstPeakDb - _burstNoiseFloorDb;
        double durationMs = decCount / _fsDec * 1e3;
        var decI = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_burstDecI);
        var decQ = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_burstDecQ);

        DecodedPacket? pkt = _decoder.DecodeBurst(
            decI,
            decQ,
            seq,
            0.0,
            _burstPeakDb,
            (float)snrDb,
            _options.Decoder,
            _log);

        if (pkt is not null)
            PacketsDecoded++;

        var record = new SurveyRecord(
            TimestampUtc: _burstStartUtc.ToString("O"),
            Cu8File: fullPath,
            SyncWord: pkt?.SyncWord,
            PayloadHex: pkt?.PayloadHex,
            HeaderHex: pkt?.HeaderHex,
            FrameType: pkt?.FrameType,
            Hop: pkt?.Hop,
            IsRepeater: pkt?.IsRepeater,
            SrcAddr: pkt?.SrcAddr,
            DstAddr: pkt?.DstAddr,
            StatusFlags: pkt?.StatusFlags,
            StatusByte: pkt?.StatusByte,
            CommandTrailer: pkt?.CommandTrailer,
            RssiDb: Math.Round(_burstPeakDb, 2),
            SnrDb: Math.Round(snrDb, 2),
            DurationMs: Math.Round(durationMs, 3),
            CfoHz: pkt?.CfoHz,
            PreambleBits: pkt?.PreambleBits,
            LengthByte: pkt?.LengthByte,
            CrcHex: pkt?.CrcHex,
            CrcOk: pkt?.CrcOk,
            SampleRate: _options.SampleRate,
            TuneFrequencyHz: _options.CenterFrequencyHz - _options.OffsetHz,
            TargetFrequencyHz: _options.CenterFrequencyHz);

        _jsonl.WriteLine(JsonSerializer.Serialize(record));
        _log?.WriteLine(
            $"  [saved] {fileName} ({_burstCu8.Length:N0} bytes) rssi={record.RssiDb:F1} dB snr={record.SnrDb:F1} dB " +
            $"sync={record.SyncWord ?? "-"} payload={record.PayloadHex ?? "-"}");

        _burstDecI.Clear();
        _burstDecQ.Clear();
        _burstCu8.SetLength(0);
    }

    public void Dispose()
    {
        _jsonl.Dispose();
        _burstCu8.Dispose();
    }
}

public static class LiveSurvey
{
    private const int ReadSize = 65_536;

    public static SurveySummary Run(SurveyOptions options, CancellationToken cancellationToken, TextWriter? log = null)
    {
        RtlSdrDeviceManager manager = RtlSdrDeviceManager.Instance;
        if (manager.CountDevices == 0)
            throw new InvalidOperationException("No RTL-SDR device found.");

        int tuneFreq = options.CenterFrequencyHz - options.OffsetHz;
        const string name = "SDRDSP survey";
        manager.OpenManagedDevice(0, name);
        try
        {
            RtlSdrManagedDevice device = manager[name];
            device.SampleRate = Frequency.FromHz(options.SampleRate);
            device.CenterFrequency = Frequency.FromHz(tuneFreq);
            device.FrequencyCorrection = options.FrequencyCorrectionPpm;

            if (options.GainDb.HasValue)
            {
                device.TunerGainMode = TunerGainModes.Manual;
                device.AGCMode = AGCModes.Disabled;
                double requested = options.GainDb.Value;
                var supported = device.SupportedTunerGains;
                double chosen = supported.Count > 0
                    ? supported.OrderBy(g => Math.Abs(g - requested)).First()
                    : requested;
                device.TunerGain = chosen;
            }
            else
            {
                device.TunerGainMode = TunerGainModes.AGC;
                device.AGCMode = AGCModes.Enabled;
            }

            device.UseRawBufferMode = true;
            device.MaxAsyncBufferSize = 8_388_608;
            device.DropSamplesOnFullBuffer = false;
            device.ResetDeviceBuffer();

            log?.WriteLine(
                $"Survey started: tune={tuneFreq / 1e6:F6} MHz (target={options.CenterFrequencyHz / 1e6:F6} MHz, offset={options.OffsetHz / 1e3:+0.0;-0.0} kHz), " +
                $"fs={options.SampleRate / 1e6:F3} MS/s, gain={(options.GainDb.HasValue ? $"{options.GainDb.Value:F1} dB" : "AGC")}, " +
                $"out={options.OutputDirectory}, jsonl={options.JsonlPath}");

            using var processor = new SurveyStreamProcessor(options, log);
            object notificationLock = new();
            bool notified = false;
            EventHandler<SamplesAvailableEventArgs> onSamples = (_, _) =>
            {
                lock (notificationLock)
                {
                    notified = true;
                    Monitor.Pulse(notificationLock);
                }
            };
            device.SamplesAvailable += onSamples;
            Stopwatch elapsed = Stopwatch.StartNew();
            try
            {
                device.StartReadSamplesAsync(ReadSize);
                try
                {
                    Stopwatch wait = Stopwatch.StartNew();
                    while (!cancellationToken.IsCancellationRequested)
                    {
                        if (options.DurationSeconds > 0 && elapsed.Elapsed.TotalSeconds >= options.DurationSeconds)
                            break;

                        if (device.AsyncReadException is Exception err)
                            throw new IOException("RTL-SDR asynchronous reading failed.", err);

                        RawSampleBuffer? buffer = device.GetRawSamplesFromAsyncBuffer();
                        if (buffer is null)
                        {
                            lock (notificationLock)
                            {
                                if (wait.Elapsed > TimeSpan.FromSeconds(5))
                                    throw new IOException("No RTL-SDR samples received for 5 seconds.");
                                if (!notified && !cancellationToken.IsCancellationRequested)
                                    Monitor.Wait(notificationLock, TimeSpan.FromMilliseconds(100));
                                notified = false;
                            }
                            continue;
                        }

                        try
                        {
                            if (buffer.ByteLength > 0 && buffer.ByteLength % 2 == 0)
                            {
                                wait.Restart();
                                processor.ProcessCu8Block(buffer.Data.AsSpan(0, buffer.ByteLength), DateTimeOffset.UtcNow);
                            }
                        }
                        finally
                        {
                            buffer.Return();
                        }
                    }
                }
                finally
                {
                    device.StopReadSamplesAsync();
                    processor.Flush();
                }
            }
            finally
            {
                device.SamplesAvailable -= onSamples;
            }

            log?.WriteLine($"Survey stopped after {elapsed.Elapsed.TotalSeconds:F1}s: saved {processor.BurstsSaved} burst(s), decoded {processor.PacketsDecoded} packet(s).");
            return new SurveySummary(processor.BurstsSaved, processor.PacketsDecoded, elapsed.Elapsed.TotalSeconds);
        }
        finally
        {
            manager.CloseManagedDevice(name);
        }
    }
}
