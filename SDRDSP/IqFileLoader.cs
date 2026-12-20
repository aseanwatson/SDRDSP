using System.Buffers.Binary;

namespace SDRDSP;

/// <summary>
/// Helpers for loading raw interleaved IQ capture files into separate float I and Q arrays.
/// </summary>
public static class IqFileLoader
{
    /// <summary>
    /// Loads unsigned 8-bit interleaved IQ samples (<c>.cu8</c>), normalizing to <c>[-1, 1]</c> and counting clipped bytes.
    /// </summary>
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

    /// <summary>
    /// Loads little-endian 32-bit float interleaved IQ samples (<c>.cf32</c>).
    /// </summary>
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
}
