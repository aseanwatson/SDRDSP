using System.Threading.Channels;
using Xunit;

namespace SDRDSP.Tests;

public class Cf32FileWriterTests
{
    [Fact]
    public async Task WritesOnlyValidBytesAndReturnsBuffers()
    {
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.cf32");
        Channel<Cf32Buffer> channel = Channel.CreateUnbounded<Cf32Buffer>();
        Cf32Buffer first = Cf32Buffer.Rent(1);
        Cf32Buffer second = Cf32Buffer.Rent(2);
        first.Memory.Span.Fill(0x12);
        second.Memory.Span.Fill(0x34);
        Assert.True(channel.Writer.TryWrite(first));
        Assert.True(channel.Writer.TryWrite(second));
        channel.Writer.Complete();
        try
        {
            await Cf32FileWriter.WriteAsync(path, channel);
            byte[] written = await File.ReadAllBytesAsync(path);
            Assert.Equal(24, written.Length);
            Assert.All(written[..8], value => Assert.Equal(0x12, value));
            Assert.All(written[8..], value => Assert.Equal(0x34, value));
            Assert.Throws<ObjectDisposedException>(() => first.Memory);
            Assert.Throws<ObjectDisposedException>(() => second.Memory);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task FileFailureClosesChannelAndReturnsQueuedBuffers()
    {
        string path = Path.GetTempFileName();
        Channel<Cf32Buffer> channel = Channel.CreateBounded<Cf32Buffer>(1);
        Cf32Buffer queued = Cf32Buffer.Rent(1);
        Cf32Buffer blocked = Cf32Buffer.Rent(1);
        Assert.True(channel.Writer.TryWrite(queued));
        Task pending = channel.Writer.WriteAsync(blocked).AsTask();
        try
        {
            await Assert.ThrowsAsync<IOException>(() => Cf32FileWriter.WriteAsync(path, channel));
            await Assert.ThrowsAsync<ChannelClosedException>(() => pending);
            Assert.Throws<ObjectDisposedException>(() => queued.Memory);
        }
        finally
        {
            blocked.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public async Task InvalidCaptureCompletesChannelWithError()
    {
        Channel<Cf32Buffer> channel = Channel.CreateUnbounded<Cf32Buffer>();
        Assert.Throws<ArgumentOutOfRangeException>(() => Capture.ToChannel(channel.Writer, 0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await channel.Reader.Completion);
    }

    [Fact]
    public async Task ProducerFailureIsPropagatedAfterQueuedBuffersAreReturned()
    {
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.cf32");
        Channel<Cf32Buffer> channel = Channel.CreateUnbounded<Cf32Buffer>();
        Cf32Buffer queued = Cf32Buffer.Rent(1);
        Assert.True(channel.Writer.TryWrite(queued));
        channel.Writer.Complete(new IOException("Capture failed."));
        try
        {
            IOException error = await Assert.ThrowsAsync<IOException>(() => Cf32FileWriter.WriteAsync(path, channel));
            Assert.Equal("Capture failed.", error.Message);
            Assert.Throws<ObjectDisposedException>(() => queued.Memory);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
