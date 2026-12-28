using System.Diagnostics;
using System.Threading.Channels;
using RtlSdrManager;
using RtlSdrManager.Modes;

namespace SDRDSP;

public static class Capture
{
    public const int SampleRate = 1_000_000;
    public const int CenterFrequency = 433_925_000;
    public const int TuningOffset = 200_000;
    private const int ReadSize = 16_384;

    public static void ToChannel(ChannelWriter<Cf32Buffer> writer, long sampleCount)
    {
        ArgumentNullException.ThrowIfNull(writer);
        Exception? failure = null;
        try
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleCount);
            CaptureSamples(writer, sampleCount);
        }
        catch (Exception ex)
        {
            failure = ex;
            throw;
        }
        finally
        {
            writer.TryComplete(failure);
        }
    }

    private static void CaptureSamples(ChannelWriter<Cf32Buffer> writer, long sampleCount)
    {
        RtlSdrDeviceManager manager = RtlSdrDeviceManager.Instance;
        if (manager.CountDevices == 0)
            throw new InvalidOperationException("No RTL-SDR device found.");

        const string name = "SDRDSP capture";
        manager.OpenManagedDevice(0, name);
        try
        {
            RtlSdrManagedDevice device = manager[name];
            device.SampleRate = Frequency.FromHz(SampleRate);
            device.CenterFrequency = Frequency.FromHz(CenterFrequency + TuningOffset);
            device.TunerGainMode = TunerGainModes.AGC;
            device.AGCMode = AGCModes.Enabled;
            device.UseRawBufferMode = true;
            device.MaxAsyncBufferSize = 1_048_576;
            device.DropSamplesOnFullBuffer = false;
            device.ResetDeviceBuffer();

            SampleProcessor processor = new SampleProcessor();
            object notificationLock = new object();
            bool notified = false;
            EventHandler<SamplesAvailableEventArgs> onSamplesAvailable = (sender, args) =>
            {
                lock (notificationLock)
                {
                    notified = true;
                    Monitor.Pulse(notificationLock);
                }
            };
            device.SamplesAvailable += onSamplesAvailable;
            try
            {
                device.StartReadSamplesAsync(ReadSize);
                try
                {
                    Stopwatch wait = Stopwatch.StartNew();
                    while (sampleCount > 0)
                    {
                        if (device.AsyncReadException is Exception error)
                            throw new IOException("RTL-SDR asynchronous reading failed.", error);

                        RawSampleBuffer? buffer = device.GetRawSamplesFromAsyncBuffer();
                        if (buffer is null)
                        {
                            lock (notificationLock)
                            {
                                TimeSpan remaining = TimeSpan.FromSeconds(5) - wait.Elapsed;
                                if (remaining <= TimeSpan.Zero)
                                {
                                    UsbDeviceReset.TryResetRtlSdr(device.DeviceInfo.Serial);
                                    throw new IOException("No RTL-SDR samples received for 5 seconds.");
                                }
                                if (!notified)
                                    Monitor.Wait(notificationLock, remaining);
                                notified = false;
                            }
                            continue;
                        }

                        try
                        {
                            if (buffer.ByteLength == 0 || buffer.ByteLength % 2 != 0)
                                throw new IOException("RTL-SDR returned an invalid raw sample buffer.");
                            wait.Restart();
                            int count = (int)Math.Min(sampleCount, buffer.SampleCount);
                            int offset = 0;
                            while (offset < count)
                            {
                                int blockSize = Math.Min(ReadSize, count - offset);
                                Cf32Buffer converted = Cf32Buffer.Rent(blockSize);
                                try
                                {
                                    processor.Process(buffer.Data.AsSpan(offset * 2, blockSize * 2), converted.Memory.Span);
                                    writer.WriteAsync(converted).AsTask().GetAwaiter().GetResult();
                                }
                                catch
                                {
                                    converted.Dispose();
                                    throw;
                                }
                                offset += blockSize;
                            }
                            sampleCount -= count;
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
                }
            }
            finally
            {
                device.SamplesAvailable -= onSamplesAvailable;
            }
        }
        finally
        {
            manager.CloseManagedDevice(name);
        }
    }
}
