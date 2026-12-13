using System.Buffers.Binary;
using Xunit;

namespace SDRDSP.Tests;

public class SampleProcessorTests
{
    [Fact]
    public void RemovesDcAndCentersNegative200KhzTone()
    {
        const int count = 20_000;
        byte[] samples = new byte[count * 2];
        for (int n = 0; n < count; n++)
        {
            double angle = -2 * Math.PI * n / 5;
            samples[n * 2] = (byte)Math.Round(150 + 60 * Math.Cos(angle));
            samples[n * 2 + 1] = (byte)Math.Round(140 + 60 * Math.Sin(angle));
        }

        byte[] bytes = new byte[count * 8];
        new SampleProcessor().Process(samples, bytes);
        double meanI = 0, meanQ = 0;
        for (int n = 10_000; n < count; n++)
        {
            meanI += BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(n * 8));
            meanQ += BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(n * 8 + 4));
        }
        meanI /= count / 2;
        meanQ /= count / 2;
        Assert.InRange(meanI, 0.46, 0.48);
        Assert.InRange(Math.Abs(meanQ), 0, 0.005);
    }

    [Fact]
    public void ProcessingAcrossBlocksMatchesSingleBlock()
    {
        byte[] samples = Enumerable.Range(0, 206)
            .Select(n => (byte)((n * 17) % 256)).ToArray();
        byte[] expected = new byte[samples.Length / 2 * 8];
        byte[] actual = new byte[expected.Length];
        new SampleProcessor().Process(samples, expected);
        SampleProcessor processor = new SampleProcessor();
        processor.Process(samples.AsSpan(0, 37 * 2), actual.AsSpan(0, 37 * 8));
        processor.Process(samples.AsSpan(37 * 2), actual.AsSpan(37 * 8));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ConstantInputDecaysToZero()
    {
        byte[] samples = Enumerable.Repeat(new byte[] { 180, 90 }, 20_000).SelectMany(pair => pair).ToArray();
        byte[] bytes = new byte[samples.Length / 2 * 8];
        new SampleProcessor().Process(samples, bytes);
        Assert.InRange(Math.Abs(BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(bytes.Length - 8))), 0, 0.00001);
        Assert.InRange(Math.Abs(BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(bytes.Length - 4))), 0, 0.00001);
    }

    [Fact]
    public void RejectsIncompletePairsAndShortOutput()
    {
        SampleProcessor processor = new SampleProcessor();
        Assert.Throws<ArgumentException>(() => processor.Process(new byte[3], new byte[16]));
        Assert.Throws<ArgumentException>(() => processor.Process(new byte[2], new byte[7]));
    }
}
