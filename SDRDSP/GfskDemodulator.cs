namespace SDRDSP;

/// <summary>
/// 2-GFSK quadrature demodulation, CFO centering, and Gardner symbol clock recovery routines.
/// </summary>
public static class GfskDemodulator
{
    /// <summary>Computes instantaneous normalized frequency deviation via a quadrature FM discriminator.</summary>
    public static float[] Demodulate(ReadOnlySpan<float> iArr, ReadOnlySpan<float> qArr, double sampleRate, double deviationHz)
    {
        float[] fm = new float[iArr.Length];
        if (iArr.Length == 0)
            return fm;

        float scale = (float)(sampleRate / (2.0 * Math.PI * deviationHz));
        float prevI = iArr[0];
        float prevQ = qArr[0];
        for (int n = 1; n < iArr.Length; n++)
        {
            float ci = iArr[n];
            float cq = qArr[n];
            float re = ci * prevI + cq * prevQ;
            float im = cq * prevI - ci * prevQ;
            fm[n] = MathF.Atan2(im, re) * scale;
            prevI = ci;
            prevQ = cq;
        }
        return fm;
    }

    /// <summary>Removes carrier frequency offset in-place using the 5th/95th percentile tone midpoint (trimming outer edge padding when possible), returning the offset in Hz.</summary>
    public static double CenterCfo(float[] fm, double deviationHz)
    {
        // Exclude outer ~8% on each end so noise inside pre/post burst padding doesn't bias the tone estimate.
        int trim = fm.Length >= 64 ? fm.Length / 12 : 0;
        int coreLen = fm.Length - 2 * trim;
        float[] core = trim > 0 ? fm.AsSpan(trim, coreLen).ToArray() : (float[])fm.Clone();
        Array.Sort(core);
        float loTone = PercentileSorted(core, 0.05);
        float hiTone = PercentileSorted(core, 0.95);
        float fmCenter = 0.5f * (loTone + hiTone);
        for (int k = 0; k < fm.Length; k++)
            fm[k] -= fmCenter;
        return fmCenter * deviationHz;
    }

    /// <summary>Recovers one sample per symbol using a Gardner timing error detector with linear interpolation and a PI loop filter.</summary>
    public static float[] GardnerTimingRecovery(float[] samples, int sps, double loopBw)
    {
        if (samples.Length < sps * 2)
            return [];

        double damping = Math.Sqrt(0.5);
        double denom = 1.0 + 2.0 * damping * loopBw + loopBw * loopBw;
        double kp = (4.0 * damping * loopBw) / denom;
        double ki = (4.0 * loopBw * loopBw) / denom;

        double omegaNom = sps;
        double omega = omegaNom;
        double omegaMin = omegaNom * 0.90;
        double omegaMax = omegaNom * 1.10;
        double mu = 0.0;

        var output = new List<float>(samples.Length / sps + 4);
        int idx = sps;
        float prevSym = InterpolateLinear(samples, idx - omegaNom);

        while (idx < samples.Length - 2)
        {
            double samplePos = idx + mu;
            if (samplePos < 0 || samplePos >= samples.Length - 1)
                break;

            float sym = InterpolateLinear(samples, samplePos);
            double midPos = samplePos - 0.5 * omega;
            float mid = midPos >= 0 && midPos < samples.Length - 1
                ? InterpolateLinear(samples, midPos)
                : 0.5f * (sym + prevSym);

            double error = Math.Clamp((prevSym - sym) * mid, -2.0, 2.0);
            omega = Math.Clamp(omega + ki * error, omegaMin, omegaMax);
            mu += omega + kp * error;

            int step = (int)Math.Floor(mu);
            mu -= step;
            idx += step;

            output.Add(sym);
            prevSym = sym;
        }

        return [.. output];
    }

    /// <summary>Returns the linearly interpolated percentile <paramref name="p"/> (in <c>[0, 1]</c>) of <paramref name="data"/>.</summary>
    public static float Percentile(float[] data, double p)
    {
        if (data.Length == 0)
            return 0f;
        float[] copy = (float[])data.Clone();
        Array.Sort(copy);
        return PercentileSorted(copy, p);
    }

    private static float PercentileSorted(float[] sorted, double p)
    {
        double rank = Math.Clamp(p, 0.0, 1.0) * (sorted.Length - 1);
        int lo = (int)Math.Floor(rank);
        int hi = Math.Min(sorted.Length - 1, lo + 1);
        float frac = (float)(rank - lo);
        return sorted[lo] + frac * (sorted[hi] - sorted[lo]);
    }

    private static float InterpolateLinear(float[] x, double pos)
    {
        int i = (int)Math.Floor(pos);
        if (i <= 0) return x[0];
        if (i >= x.Length - 1) return x[^1];
        float frac = (float)(pos - i);
        return x[i] + frac * (x[i + 1] - x[i]);
    }
}
