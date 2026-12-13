using System.Buffers;

namespace SDRDSP;

public sealed class Cf32Buffer : IDisposable
{
    private byte[]? data;
    public int ByteLength { get; }

    private Cf32Buffer(int sampleCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleCount);
        ByteLength = checked(sampleCount * 8);
        data = ArrayPool<byte>.Shared.Rent(ByteLength);
    }

    public static Cf32Buffer Rent(int sampleCount) => new Cf32Buffer(sampleCount);

    public Memory<byte> Memory =>
        (data ?? throw new ObjectDisposedException(nameof(Cf32Buffer))).AsMemory(0, ByteLength);

    public void Dispose()
    {
        byte[]? buffer = Interlocked.Exchange(ref data, null);
        if (buffer is not null)
            ArrayPool<byte>.Shared.Return(buffer);
    }
}
