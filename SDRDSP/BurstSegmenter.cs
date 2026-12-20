namespace SDRDSP;

/// <summary>
/// Represents a single isolated RF burst within a decimated IQ array.
/// </summary>
public readonly record struct BurstSegment(int Start, int End, float PeakDb, float SnrDb);

/// <summary>
/// RSSI-based burst segmenter using a sliding-window power average and hysteresis thresholds.
/// </summary>
public static class BurstSegmenter
{
    /// <summary>
    /// Isolates bursts exceeding <paramref name="snrOnDb"/> above the 20th-percentile noise floor until dropping below <paramref name="snrOffDb"/>.
    /// </summary>
    public static (List<BurstSegment> Bursts, double NoiseFloorDb) Segment(
        float[] iArr,
        float[] qArr,
        double sampleRate,
        double smoothUs,
        double snrOnDb,
        double snrOffDb,
        double minBurstMs,
        double padMs)
    {
        int n = iArr.Length;
        int win = Math.Max(1, (int)Math.Round(sampleRate * smoothUs * 1e-6));
        float[] rssiDb = new float[n];

        double sum = 0.0;
        for (int k = 0; k < n; k++)
        {
            double p = iArr[k] * (double)iArr[k] + qArr[k] * (double)qArr[k];
            sum += p;
            if (k >= win)
            {
                int old = k - win;
                sum -= iArr[old] * (double)iArr[old] + qArr[old] * (double)qArr[old];
            }
            int denom = Math.Min(k + 1, win);
            double avg = Math.Max(sum / denom, 1e-12);
            rssiDb[k] = (float)(10.0 * Math.Log10(avg));
        }

        double noiseFloorDb = GfskDemodulator.Percentile(rssiDb, 0.20);
        double threshOn = noiseFloorDb + snrOnDb;
        double threshOff = noiseFloorDb + snrOffDb;
        int minSamples = Math.Max(1, (int)Math.Round(sampleRate * minBurstMs * 1e-3));
        int padSamples = Math.Max(0, (int)Math.Round(sampleRate * padMs * 1e-3));

        var bursts = new List<BurstSegment>();
        bool inBurst = false;
        int start = 0;
        float peak = float.NegativeInfinity;

        for (int k = 0; k < n; k++)
        {
            float v = rssiDb[k];
            if (!inBurst)
            {
                if (v >= threshOn)
                {
                    inBurst = true;
                    start = k;
                    peak = v;
                }
            }
            else
            {
                if (v > peak) peak = v;
                if (v < threshOff)
                {
                    inBurst = false;
                    if (k - start >= minSamples)
                    {
                        int ps = Math.Max(0, start - padSamples);
                        int pe = Math.Min(n, k + padSamples);
                        AddOrMergeBurst(bursts, new BurstSegment(ps, pe, peak, (float)(peak - noiseFloorDb)));
                    }
                }
            }
        }

        if (inBurst && n - start >= minSamples)
        {
            int ps = Math.Max(0, start - padSamples);
            AddOrMergeBurst(bursts, new BurstSegment(ps, n, peak, (float)(peak - noiseFloorDb)));
        }

        return (bursts, noiseFloorDb);
    }

    private static void AddOrMergeBurst(List<BurstSegment> bursts, BurstSegment next)
    {
        if (bursts.Count > 0 && next.Start <= bursts[^1].End)
        {
            var prev = bursts[^1];
            bursts[^1] = new BurstSegment(
                prev.Start,
                Math.Max(prev.End, next.End),
                Math.Max(prev.PeakDb, next.PeakDb),
                Math.Max(prev.SnrDb, next.SnrDb));
            return;
        }

        bursts.Add(next);
    }
}
