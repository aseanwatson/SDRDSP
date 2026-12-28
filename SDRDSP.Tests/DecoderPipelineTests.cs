using System.Buffers.Binary;
using SDRDSP;
using Xunit;

namespace SDRDSP.Tests;

public sealed class DecoderPipelineTests
{
    [Fact]
    public void Process_DecodesSyntheticOffCenter2GfskPacketWithDcSpike()
    {
        const double fs = 1_600_000.0;
        const double symbolRate = 40_000.0;
        const int sps = (int)(fs / symbolRate);
        const double fdev = 20_000.0;
        const double offsetHz = 250_000.0;

        byte[] payload = "HELLO_SI4463"u8.ToArray();
        byte[] sync = [0x2D, 0xD4, 0x2D, 0xD4];
        byte[] preamble = [0xAA, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA];

        byte[] body = new byte[1 + payload.Length];
        body[0] = (byte)payload.Length;
        payload.CopyTo(body, 1);

        ushort crc = PacketFramer.Crc16Ibm(payload);
        byte[] crcBytes = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(crcBytes, crc);

        byte[] frame = [.. preamble, .. sync, .. body, .. crcBytes];

        // Expand bits to NRZ and Gaussian-smooth (BT ~ 0.5 approximation via moving-average cascade)
        int bitCount = frame.Length * 8;
        float[] nrz = new float[bitCount * sps];
        for (int b = 0; b < bitCount; b++)
        {
            int bit = (frame[b / 8] >> (7 - (b % 8))) & 1;
            float sym = bit == 1 ? 1f : -1f;
            for (int k = 0; k < sps; k++)
                nrz[b * sps + k] = sym;
        }

        float[] smooth = GaussianApprox(nrz, sigmaSamples: (float)(0.265 * sps));

        int totalSamples = (int)(fs * 0.08);
        int startSample = (int)(fs * 0.02);
        float[] iArr = new float[totalSamples];
        float[] qArr = new float[totalSamples];

        double phase = 0.0;
        double dPhaseScale = 2.0 * Math.PI * fdev / fs;
        for (int k = 0; k < smooth.Length; k++)
        {
            phase += smooth[k] * dPhaseScale;
            int idx = startSample + k;
            double carrierPhase = 2.0 * Math.PI * offsetHz * idx / fs;
            double totalPhase = phase + carrierPhase;
            iArr[idx] = 0.35f * (float)Math.Cos(totalPhase);
            qArr[idx] = 0.35f * (float)Math.Sin(totalPhase);
        }

        // Add DC spike + low-level deterministic noise
        var rng = new Random(42);
        for (int n = 0; n < totalSamples; n++)
        {
            iArr[n] += 0.08f + (float)((rng.NextDouble() - 0.5) * 0.01);
            qArr[n] += 0.05f + (float)((rng.NextDouble() - 0.5) * 0.01);
        }

        var options = new DecoderOptions
        {
            SampleRate = fs,
            OffsetHz = offsetHz,
            SkipDcAndTranslate = false,
            Decimation = 5,
            SymbolRate = symbolRate,
            DeviationHz = fdev,
            ExpectedSyncHex = "2DD42DD4",
            Verbose = false,
        };

        var result = new DecoderPipeline().Process(iArr, qArr, options);

        Assert.Equal(1, result.BurstCount);
        Assert.Single(result.Packets);
        var pkt = result.Packets[0];
        Assert.Equal("2DD42DD4", pkt.Raw.SyncWord);
        Assert.True(pkt.Raw.SyncMatchesExpected);
        Assert.Equal(payload.Length, pkt.Raw.LengthByte);
        Assert.Equal(Convert.ToHexString(payload), pkt.Raw.PayloadHex);
        Assert.True(pkt.Raw.CrcOk);
        Assert.IsType<UnknownFrameInfo>(pkt.Frame);
    }

    [Fact]
    public void ArcPulse2FrameInfo_ParsesSubclassesAndUnknownFallback()
    {
        var status = Assert.IsType<StatusFrameInfo>(
            ArcPulse2FrameInfo.Parse(Convert.FromHexString("45D1AF33197C40B7945200010060")));
        Assert.Equal("45D1", status.HeaderHex);
        Assert.Equal(1, status.Hop);
        Assert.True(status.IsRepeater);
        Assert.Equal("AF33197C", status.SrcAddr);
        Assert.Equal("40B79452", status.DstAddr);
        Assert.Equal("000100", status.StatusFlags);
        Assert.Equal(0x60, status.StatusByte);
        Assert.Null(CommandFrameInfo.TryParse(Convert.FromHexString("45D1AF33197C40B7945200010060")));

        var ack = Assert.IsType<AckFrameInfo>(
            ArcPulse2FrameInfo.Parse(Convert.FromHexString("42C1022D45B4D63BCEEF000100")));
        Assert.Equal(0, ack.Hop);
        Assert.False(ack.IsRepeater);
        Assert.Equal("022D45B4", ack.SrcAddr);
        Assert.Equal("D63BCEEF", ack.DstAddr);

        var cmd = Assert.IsType<CommandFrameInfo>(
            ArcPulse2FrameInfo.Parse(Convert.FromHexString("15E1911E4928C327E803A4A62B63050120")));
        Assert.Equal(1, cmd.Hop);
        Assert.True(cmd.IsRepeater);
        Assert.Equal("050120", cmd.CommandTrailer);

        var tel = Assert.IsType<TelemetryFrameInfo>(
            ArcPulse2FrameInfo.Parse(Convert.FromHexString("12E28995EC18321A7134F498703DD79201840064B4")));
        Assert.Equal(0, tel.Hop);
        Assert.False(tel.IsRepeater);
        Assert.Equal("00", tel.MotionFlags);
        Assert.Equal(100, tel.ClosedPercent);
        Assert.Equal(180, tel.TiltDegrees);

        var telMoving = Assert.IsType<TelemetryFrameInfo>(
            ArcPulse2FrameInfo.Parse(Convert.FromHexString("12E2C676C8DFCD64A98061D97837502D130E201D9D")));
        Assert.Equal("20", telMoving.MotionFlags);
        Assert.Equal(29, telMoving.ClosedPercent);
        Assert.Equal(157, telMoving.TiltDegrees);

        var remote = Assert.IsType<RemoteFrameInfo>(
            ArcPulse2FrameInfo.Parse(Convert.FromHexString("15C17DB784AA59EE1F158A89731C35BD85DC")));
        Assert.Equal(1, remote.Hop);
        Assert.True(remote.IsRepeater);

        var unknown = Assert.IsType<UnknownFrameInfo>(
            ArcPulse2FrameInfo.Parse(Convert.FromHexString("92FF1234")));
        Assert.Equal("92FF", unknown.HeaderHex);
        Assert.Equal(0, unknown.Hop);
        Assert.False(unknown.IsRepeater);
    }

    [Fact]
    public void BurstSegmenter_MergesOverlappingPaddedBursts()
    {
        const double fs = 100_000.0;
        int n = 4000;
        float[] iArr = new float[n];
        float[] qArr = new float[n];
        // Two bursts separated by only 10 samples (0.1 ms), with 0.5 ms padding -> must merge into 1.
        for (int k = 1000; k < 1500; k++) iArr[k] = 1f;
        for (int k = 1510; k < 2000; k++) iArr[k] = 1f;

        var (bursts, _) = BurstSegmenter.Segment(iArr, qArr, fs, smoothUs: 10, snrOnDb: 10, snrOffDb: 5, minBurstMs: 0.5, padMs: 0.5);
        Assert.Single(bursts);
        Assert.True(bursts[0].Start < 1000);
        Assert.True(bursts[0].End > 2000);
    }

    [Fact]
    public void PacketFramer_MatchesInvertedSyncWord()
    {
        byte[] sync = [0x2D, 0xD4, 0x2D, 0xD4];
        byte[] payload = [0x04, 0xDE, 0xAD, 0xBE, 0xEF];
        byte[] frame = [0xAA, 0xAA, 0xAA, .. sync, .. payload, 0x00, 0x00];
        byte[] bits = new byte[frame.Length * 8];
        for (int b = 0; b < bits.Length; b++)
            bits[b] = (byte)(1 - ((frame[b / 8] >> (7 - (b % 8))) & 1)); // inverted!

        var res = PacketFramer.DecodeFrameFromBits(bits, sync, minPreambleBits: 16);
        Assert.NotNull(res);
        Assert.True(res.Inverted);
        Assert.Equal(sync, res.SyncBytes);
        Assert.Equal(4, res.LengthByte);
        Assert.Equal([0xDE, 0xAD, 0xBE, 0xEF], res.Payload);
    }

    [Fact]
    public void GfskDemodulator_RecoversBitsWithTimingOffsetAndCfo()
    {
        const double fs = 320_000.0;
        const double symbolRate = 40_000.0 * 1.002; // +2000 ppm symbol rate mismatch
        const double cfoHz = 3500.0;
        const double fdev = 20_000.0;
        byte[] sync = [0x2D, 0xD4, 0x2D, 0xD4];
        byte[] payload = [0x04, 0x12, 0x34, 0x56, 0x78];
        byte[] frame = [0xAA, 0xAA, 0xAA, 0xAA, 0xAA, .. sync, .. payload, 0x00, 0x00];
        int totalBits = frame.Length * 8;
        int n = (int)Math.Ceiling(totalBits * fs / symbolRate) + 40;
        float[] iArr = new float[n];
        float[] qArr = new float[n];

        double phase = 0.0;
        double dPhaseScale = 2.0 * Math.PI / fs;
        for (int k = 0; k < n; k++)
        {
            int bitIdx = Math.Min(totalBits - 1, (int)(k * symbolRate / fs));
            int bit = (frame[bitIdx / 8] >> (7 - (bitIdx % 8))) & 1;
            double instFreq = (bit == 1 ? fdev : -fdev) + cfoHz;
            phase += instFreq * dPhaseScale;
            iArr[k] = (float)Math.Cos(phase);
            qArr[k] = (float)Math.Sin(phase);
        }

        float[] fm = GfskDemodulator.Demodulate(iArr, qArr, fs, fdev);
        double estCfo = GfskDemodulator.CenterCfo(fm, fdev);
        Assert.InRange(estCfo, cfoHz - 1500, cfoHz + 1500);

        float[] syms = GfskDemodulator.GardnerTimingRecovery(fm, sps: 8, loopBw: 0.03);
        byte[] bits = new byte[syms.Length];
        for (int k = 0; k < syms.Length; k++)
            bits[k] = (byte)(syms[k] > 0f ? 1 : 0);

        var res = PacketFramer.DecodeFrameFromBits(bits, sync, minPreambleBits: 16);
        Assert.NotNull(res);
        Assert.Equal(sync, res.SyncBytes);
        Assert.Equal([0x12, 0x34, 0x56, 0x78], res.Payload);
    }

    [Fact]
    public void DecoderOptions_ValidateRejectsInvalidSettings()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DecoderOptions { DcPole = 1.0f }.Validate());
        Assert.Throws<ArgumentException>(() => new DecoderOptions { SnrOnDb = 5, SnrOffDb = 10 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new DecoderOptions { LpfCutoffHz = 600_000, SampleRate = 1_000_000 }.Validate());
    }

    [Fact]
    public void SurveyOptions_DefaultSampleRateValidatesAtSixSps()
    {
        var opts = new SurveyOptions();
        opts.Decoder.Validate();
        Assert.Equal(1_200_000, opts.SampleRate);
        Assert.Equal(opts.SampleRate, opts.Decoder.SampleRate);
        Assert.Equal(6, (int)Math.Round(opts.Decoder.SampleRate / opts.Decoder.Decimation / opts.Decoder.SymbolRate));
    }

    [Fact]
    public void UsbDeviceReset_FindRtlSdrDevicePathMatchesVendorProductAndSerial()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "sdrdsp_usb_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            string other = Path.Combine(tempRoot, "1-1");
            Directory.CreateDirectory(other);
            File.WriteAllText(Path.Combine(other, "idVendor"), "1d6b\n");
            File.WriteAllText(Path.Combine(other, "idProduct"), "0002\n");
            File.WriteAllText(Path.Combine(other, "busnum"), "1\n");
            File.WriteAllText(Path.Combine(other, "devnum"), "1\n");

            string sdr1 = Path.Combine(tempRoot, "1-2");
            Directory.CreateDirectory(sdr1);
            File.WriteAllText(Path.Combine(sdr1, "idVendor"), "0bda\n");
            File.WriteAllText(Path.Combine(sdr1, "idProduct"), "2838\n");
            File.WriteAllText(Path.Combine(sdr1, "busnum"), "1\n");
            File.WriteAllText(Path.Combine(sdr1, "devnum"), "4\n");
            File.WriteAllText(Path.Combine(sdr1, "serial"), "00000001\n");

            string sdr2 = Path.Combine(tempRoot, "1-3");
            Directory.CreateDirectory(sdr2);
            File.WriteAllText(Path.Combine(sdr2, "idVendor"), "0bda\n");
            File.WriteAllText(Path.Combine(sdr2, "idProduct"), "2832\n");
            File.WriteAllText(Path.Combine(sdr2, "busnum"), "2\n");
            File.WriteAllText(Path.Combine(sdr2, "devnum"), "12\n");
            File.WriteAllText(Path.Combine(sdr2, "serial"), "00000002\n");

            string devRoot = "/dev/bus/usb";
            Assert.Equal(Path.Combine(devRoot, "002", "012"), UsbDeviceReset.FindRtlSdrDevicePath(tempRoot, devRoot, "00000002"));
            Assert.Equal(Path.Combine(devRoot, "001", "004"), UsbDeviceReset.FindRtlSdrDevicePath(tempRoot, devRoot, "00000001"));
            Assert.Null(UsbDeviceReset.FindRtlSdrDevicePath(tempRoot, devRoot, "99999999"));
            Assert.NotNull(UsbDeviceReset.FindRtlSdrDevicePath(tempRoot, devRoot, null));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void PacketFramer_ValidatesRealCapturedCrc16IbmFrames()
    {
        Assert.Equal(0xA280, PacketFramer.Crc16Ibm(Convert.FromHexString("45D145E50C8E40B794520001004A")));
        Assert.Equal(0x7034, PacketFramer.Crc16Ibm(Convert.FromHexString("12E28995EC18321A7134F498703DD79201840064B4")));
    }

    private static float[] GaussianApprox(float[] input, float sigmaSamples)
    {
        int half = Math.Max(1, (int)Math.Ceiling(3 * sigmaSamples));
        float[] kernel = new float[half * 2 + 1];
        float sum = 0f;
        for (int i = -half; i <= half; i++)
        {
            float v = MathF.Exp(-(i * i) / (2f * sigmaSamples * sigmaSamples));
            kernel[i + half] = v;
            sum += v;
        }
        for (int i = 0; i < kernel.Length; i++)
            kernel[i] /= sum;

        float[] output = new float[input.Length];
        for (int n = 0; n < input.Length; n++)
        {
            float acc = 0f;
            for (int k = -half; k <= half; k++)
            {
                int src = Math.Clamp(n + k, 0, input.Length - 1);
                acc += input[src] * kernel[k + half];
            }
            output[n] = acc;
        }
        return output;
    }
}
