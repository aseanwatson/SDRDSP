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

        ushort crc = DecoderPipeline.Crc16Ccitt(body);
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
