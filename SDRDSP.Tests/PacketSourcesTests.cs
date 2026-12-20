using System.Buffers.Binary;
using System.Text.Json;
using SDRDSP.PacketSources;
using Xunit;

namespace SDRDSP.Tests;

public sealed class PacketSourcesTests
{
    [Fact]
    public async Task Si4463PacketSource_ParsesStatusAndTelemetryIntoDecodedPackets()
    {
        byte[] statusPayload = Convert.FromHexString("45D145E50C8E40B794520001004A");
        byte[] statusCrc = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(statusCrc, PacketFramer.Crc16Ibm(statusPayload));

        byte[] telPayload = Convert.FromHexString("12E28995EC18321A7134F498703DD79201840064B4");
        byte[] telCrc = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(telCrc, PacketFramer.Crc16Ibm(telPayload));

        var fake = new FakeSi4463Reader(
            new Si4463RawPacket(statusPayload, statusCrc, RssiDbm: -68.5, AfcHz: -1200, DateTimeOffset.UtcNow),
            new Si4463RawPacket(telPayload, telCrc, RssiDbm: -71.0, AfcHz: -900, DateTimeOffset.UtcNow));

        var source = new Si4463PacketSource(fake);
        var events = new List<PacketSourceEvent>();
        await foreach (var ev in source.ReadPacketsAsync())
            events.Add(ev);

        Assert.Equal(2, events.Count);
        Assert.Equal("si4463", events[0].SourceKind);
        Assert.True(events[0].Packet.Raw.CrcOk);
        var status = Assert.IsType<StatusFrameInfo>(events[0].Packet.Frame);
        Assert.Equal("45E50C8E", status.SrcAddr);
        Assert.Equal("40B79452", status.DstAddr);
        Assert.Equal(0x4A, status.StatusByte);

        Assert.True(events[1].Packet.Raw.CrcOk);
        var tel = Assert.IsType<TelemetryFrameInfo>(events[1].Packet.Frame);
        Assert.Equal(100, tel.ClosedPercent);
        Assert.Equal(180, tel.TiltDegrees);
    }

    [Fact]
    public async Task SurveyFolderPacketSource_ReadsJsonlAndPreservesStartSample()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "sdrdsp_survey_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            const double fs = 1_600_000.0;
            const double symbolRate = 40_000.0;
            const int sps = (int)(fs / symbolRate);
            const double fdev = 20_000.0;
            const double offsetHz = 250_000.0;

            byte[] payload = Convert.FromHexString("45D145E50C8E40B794520001004A");
            byte[] crc = new byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(crc, PacketFramer.Crc16Ibm(payload));
            byte[] frame = [0xAA, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA, 0x2D, 0xD4, 0x2D, 0xD4, (byte)payload.Length, .. payload, .. crc];

            int bitCount = frame.Length * 8;
            int totalSamples = (bitCount * sps) + 3200;
            byte[] cu8 = new byte[totalSamples * 2];
            double phase = 0.0;
            for (int n = 0; n < totalSamples; n++)
            {
                int bitIdx = n < 1600 ? 0 : Math.Min(bitCount - 1, (n - 1600) / sps);
                int bit = (frame[bitIdx / 8] >> (7 - (bitIdx % 8))) & 1;
                double instFreq = (bit == 1 ? fdev : -fdev) + offsetHz;
                phase += 2.0 * Math.PI * instFreq / fs;
                float amp = (n >= 1600 && n < 1600 + bitCount * sps) ? 0.5f : 0.0f;
                cu8[n * 2] = (byte)Math.Clamp(Math.Round(amp * Math.Cos(phase) * 127.5 + 127.5), 0, 255);
                cu8[n * 2 + 1] = (byte)Math.Clamp(Math.Round(amp * Math.Sin(phase) * 127.5 + 127.5), 0, 255);
            }

            string cu8Path = Path.Combine(tempDir, "burst_000001.cu8");
            await File.WriteAllBytesAsync(cu8Path, cu8);

            string jsonlPath = Path.Combine(tempDir, "survey.jsonl");
            var record = new
            {
                timestamp = "2026-12-20T12:00:00+00:00",
                cu8_file = cu8Path,
                start_sample = 50000,
                sample_rate = (int)fs,
                tune_freq_hz = 433_675_000,
                target_freq_hz = 433_925_000,
            };
            await File.WriteAllTextAsync(jsonlPath, JsonSerializer.Serialize(record) + "\n");

            var source = new SurveyFolderPacketSource(tempDir, new DecoderOptions
            {
                SampleRate = fs,
                OffsetHz = offsetHz,
                Decimation = 5,
                SymbolRate = symbolRate,
                DeviationHz = fdev,
            });

            var events = new List<PacketSourceEvent>();
            await foreach (var ev in source.ReadPacketsAsync())
                events.Add(ev);

            Assert.Single(events);
            Assert.Equal("survey", events[0].SourceKind);
            Assert.True(events[0].Packet.StartSample >= 50000);
            Assert.True(events[0].Packet.Raw.CrcOk);
            var status = Assert.IsType<StatusFrameInfo>(events[0].Packet.Frame);
            Assert.Equal("45E50C8E", status.SrcAddr);
            Assert.Equal(0x4A, status.StatusByte);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class FakeSi4463Reader(params Si4463RawPacket[] packets) : ISi4463PacketReader
    {
        private readonly Queue<Si4463RawPacket> _queue = new(packets);

        public Task<Si4463RawPacket?> ReadNextPacketAsync(CancellationToken cancellationToken) =>
            Task.FromResult(_queue.Count > 0 ? _queue.Dequeue() : null);
    }
}
