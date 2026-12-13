using System.Threading.Channels;

namespace SDRDSP;

public static class Cf32FileWriter
{
    public static async Task WriteAsync(string path, Channel<Cf32Buffer> channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            await using FileStream output = new FileStream(
                path, FileMode.CreateNew, FileAccess.Write, FileShare.Read,
                bufferSize: 64 * 1024, useAsync: true);
            await foreach (Cf32Buffer buffer in channel.Reader.ReadAllAsync())
            {
                using (buffer)
                    await output.WriteAsync(buffer.Memory);
            }
            await output.FlushAsync();
        }
        catch (Exception ex)
        {
            channel.Writer.TryComplete(ex);
            throw;
        }
        finally
        {
            while (channel.Reader.TryRead(out Cf32Buffer? buffer))
                buffer.Dispose();
        }
    }
}
