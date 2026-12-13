using System.Buffers.Binary;

namespace SDRDSP;

internal sealed class SampleProcessor
{
    private const float DcPole = 0.999f;
    private static readonly float[] Cosine = [1f, 0.309016994f, -0.809016994f, -0.809016994f, 0.309016994f];
    private static readonly float[] Sine = [0f, 0.951056516f, 0.587785252f, -0.587785252f, -0.951056516f];

    private float previousI;
    private float previousQ;
    private float filteredI;
    private float filteredQ;
    private int phase;

    internal void Process(ReadOnlySpan<byte> samples, Span<byte> output)
    {
        if (samples.Length % 2 != 0)
            throw new ArgumentException("Input must contain complete I/Q pairs.", nameof(samples));
        if (output.Length < checked(samples.Length / 2 * 8))
            throw new ArgumentException("Output buffer is too small.", nameof(output));

        for (int index = 0; index < samples.Length; index += 2)
        {
            float i = (samples[index] - 127.5f) / 128f;
            float q = (samples[index + 1] - 127.5f) / 128f;
            filteredI = i - previousI + DcPole * filteredI;
            filteredQ = q - previousQ + DcPole * filteredQ;
            previousI = i;
            previousQ = q;

            float real = filteredI * Cosine[phase] - filteredQ * Sine[phase];
            float imaginary = filteredI * Sine[phase] + filteredQ * Cosine[phase];
            BinaryPrimitives.WriteSingleLittleEndian(output, real);
            BinaryPrimitives.WriteSingleLittleEndian(output[4..], imaginary);
            output = output[8..];
            phase = (phase + 1) % 5;
        }
    }
}
