namespace ChromaSwitch.Core;

/// <summary>
/// Converts NVIDIA Control Panel brightness / contrast / gamma into a 256-entry gamma ramp.
/// NVCP stores both percentage sliders internally as 80–120 (100 = neutral), i.e. ±20 %:
/// contrast is a 0.8×–1.2× gain around mid-grey, brightness a ±0.2 offset, and gamma the
/// usual power curve. Evaluated in floating point for smooth 16-bit output.
/// </summary>
public static class GammaMath
{
    public const int RampSize = 256;

    /// <summary>Strength of the brightness/contrast sliders at 0 % / 100 % (NVCP: ±20 %).</summary>
    public const double SliderRange = 0.2;

    /// <summary>Maps a normalized input (0–1) through the given channel values. Output is 0–1.</summary>
    public static double Map(double x, ChannelValues ch)
    {
        double b = (ch.Brightness - 50) / 50.0;   // -1 … 1
        double c = (ch.Contrast - 50) / 50.0;     // -1 … 1
        double g = Math.Clamp(ch.Gamma, ChannelValues.MinGamma, ChannelValues.MaxGamma);
        return Map(x, b, c, g);
    }

    /// <param name="b">Brightness, -1 … 1.</param>
    /// <param name="c">Contrast, -1 … 1.</param>
    /// <param name="g">Gamma, 0.3 … 2.8.</param>
    public static double Map(double x, double b, double c, double g)
    {
        // Contrast: gain around mid-grey.
        double j = (x - 0.5) * (1 + c * SliderRange) + 0.5;
        j = Math.Clamp(j, 0, 1);
        // Gamma: power curve (g > 1 brightens shadows, like NVCP).
        double v = Math.Abs(g - 1.0) < 1e-9 ? j : Math.Pow(j, 1.0 / g);
        // Brightness: offset.
        v += b * SliderRange;
        return Math.Clamp(v, 0, 1);
    }

    /// <summary>Builds a Win32 gamma ramp (R[256], G[256], B[256]).</summary>
    public static ushort[] BuildRamp(ColorSettings s)
    {
        var ramp = new ushort[RampSize * 3];
        for (int ch = 0; ch < 3; ch++)
        {
            var values = s[ch];
            for (int i = 0; i < RampSize; i++)
            {
                double v = Map(i / 255.0, values);
                ramp[ch * RampSize + i] = (ushort)Math.Round(v * 65535.0);
            }
        }
        return ramp;
    }

    public static ushort[] IdentityRamp()
    {
        var ramp = new ushort[RampSize * 3];
        for (int ch = 0; ch < 3; ch++)
            for (int i = 0; i < RampSize; i++)
                ramp[ch * RampSize + i] = (ushort)(i * 257);
        return ramp;
    }

    /// <summary>Blends a ramp toward identity: t = 1 keeps the ramp, t = 0 is identity.</summary>
    public static ushort[] BlendTowardIdentity(ushort[] ramp, double t)
    {
        var result = new ushort[ramp.Length];
        for (int k = 0; k < ramp.Length; k++)
        {
            double ident = (k % RampSize) * 257.0;
            result[k] = (ushort)Math.Round(ident + (ramp[k] - ident) * t);
        }
        return result;
    }

    /// <summary>Largest absolute difference between two ramps.</summary>
    public static int MaxDifference(ushort[] a, ushort[] b)
    {
        int max = 0;
        for (int k = 0; k < Math.Min(a.Length, b.Length); k++)
            max = Math.Max(max, Math.Abs(a[k] - b[k]));
        return max;
    }

    /// <summary>True when the ramp is (close to) a straight line — i.e. no adjustment active.</summary>
    public static bool IsIdentity(ushort[] ramp, int tolerance = 300)
    {
        for (int k = 0; k < ramp.Length; k++)
        {
            int i = k % RampSize;
            // Drivers report identity either as i*257 or i*256 (i << 8).
            if (Math.Abs(ramp[k] - i * 257) > tolerance && Math.Abs(ramp[k] - i * 256) > tolerance) return false;
        }
        return true;
    }

    /// <summary>
    /// Estimates NVIDIA-style values that reproduce an existing ramp (used to import whatever
    /// another tool left on the screen). Coarse grid search, then a fine search around the best hit.
    /// </summary>
    public static ChannelValues Fit(ushort[] ramp, int channel)
    {
        var target = new double[32];
        var xs = new double[32];
        for (int k = 0; k < 32; k++)
        {
            int i = (int)Math.Round(k * 255.0 / 31.0);
            xs[k] = i / 255.0;
            target[k] = ramp[channel * RampSize + i] / 65535.0;
        }

        double Err(double b, double c, double g)
        {
            double e = 0;
            for (int k = 0; k < 32; k++) { double d = Map(xs[k], b, c, g) - target[k]; e += d * d; }
            return e;
        }

        double bb = 0, bc = 0, bg = 1, best = double.MaxValue;
        for (double b = -1; b <= 1.0001; b += 0.1)
            for (double c = -1; c <= 1.0001; c += 0.1)
                for (double g = 0.3; g <= 2.8001; g += 0.1)
                {
                    double e = Err(b, c, g);
                    if (e < best) { best = e; bb = b; bc = c; bg = g; }
                }

        double cb = bb, cc = bc, cg = bg;
        for (double b = cb - 0.1; b <= cb + 0.1001; b += 0.01)
            for (double c = cc - 0.1; c <= cc + 0.1001; c += 0.01)
                for (double g = cg - 0.1; g <= cg + 0.1001; g += 0.01)
                {
                    if (b < -1 || b > 1 || c < -1 || c > 1 || g < 0.3 || g > 2.8) continue;
                    double e = Err(b, c, g);
                    if (e < best) { best = e; bb = b; bc = c; bg = g; }
                }

        return new ChannelValues
        {
            Brightness = Math.Round(50 + bb * 50),
            Contrast = Math.Round(50 + bc * 50),
            Gamma = Math.Round(bg, 2),
        };
    }
}
