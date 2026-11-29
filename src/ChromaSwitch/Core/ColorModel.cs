using System.Text.Json.Serialization;

namespace ChromaSwitch.Core;

/// <summary>
/// Brightness / contrast / gamma for one channel, expressed exactly like the
/// NVIDIA Control Panel sliders: brightness and contrast are 0–100 % (50 = neutral),
/// gamma is 0.30–2.80 (1.00 = neutral).
/// </summary>
public sealed class ChannelValues
{
    public const double MinPercent = 0, MaxPercent = 100, NeutralPercent = 50;
    public const double MinGamma = 0.30, MaxGamma = 2.80, NeutralGamma = 1.0;

    public double Brightness { get; set; } = NeutralPercent;
    public double Contrast { get; set; } = NeutralPercent;
    public double Gamma { get; set; } = NeutralGamma;

    public ChannelValues Clone() => new() { Brightness = Brightness, Contrast = Contrast, Gamma = Gamma };

    public void Sanitize()
    {
        Brightness = Clamp(Brightness, MinPercent, MaxPercent, NeutralPercent);
        Contrast = Clamp(Contrast, MinPercent, MaxPercent, NeutralPercent);
        Gamma = Clamp(Gamma, MinGamma, MaxGamma, NeutralGamma);
    }

    [JsonIgnore] public bool IsNeutral => Math.Abs(Brightness - 50) < 0.01 && Math.Abs(Contrast - 50) < 0.01 && Math.Abs(Gamma - 1) < 0.001;

    public bool SameAs(ChannelValues o) =>
        Math.Abs(Brightness - o.Brightness) < 0.001 && Math.Abs(Contrast - o.Contrast) < 0.001 && Math.Abs(Gamma - o.Gamma) < 0.0001;

    public static ChannelValues Lerp(ChannelValues a, ChannelValues b, double t) => new()
    {
        Brightness = a.Brightness + (b.Brightness - a.Brightness) * t,
        Contrast = a.Contrast + (b.Contrast - a.Contrast) * t,
        Gamma = a.Gamma + (b.Gamma - a.Gamma) * t,
    };

    internal static double Clamp(double v, double min, double max, double fallback)
        => double.IsNaN(v) || double.IsInfinity(v) ? fallback : Math.Clamp(v, min, max);
}

/// <summary>A complete color look: per-channel B/C/G plus digital vibrance and hue.</summary>
public sealed class ColorSettings
{
    public const double NeutralVibrance = 50;

    public ChannelValues Red { get; set; } = new();
    public ChannelValues Green { get; set; } = new();
    public ChannelValues Blue { get; set; } = new();

    /// <summary>Digital vibrance / saturation, 0–100 % (50 = driver default), like NVCP.</summary>
    public double Vibrance { get; set; } = NeutralVibrance;

    /// <summary>Hue rotation in degrees, 0–359 (0 = none), like NVCP.</summary>
    public int Hue { get; set; }

    public static ColorSettings Neutral => new();

    public ColorSettings Clone() => new()
    {
        Red = Red.Clone(), Green = Green.Clone(), Blue = Blue.Clone(), Vibrance = Vibrance, Hue = Hue,
    };

    public void Sanitize()
    {
        Red ??= new(); Green ??= new(); Blue ??= new();
        Red.Sanitize(); Green.Sanitize(); Blue.Sanitize();
        Vibrance = ChannelValues.Clamp(Vibrance, 0, 100, NeutralVibrance);
        Hue = ((Hue % 360) + 360) % 360;
    }

    public ChannelValues this[int channel] => channel switch { 0 => Red, 1 => Green, _ => Blue };

    [JsonIgnore] public bool GammaIsNeutral => Red.IsNeutral && Green.IsNeutral && Blue.IsNeutral;
    [JsonIgnore] public bool IsNeutral => GammaIsNeutral && Math.Abs(Vibrance - 50) < 0.01 && Hue == 0;

    public bool SameGammaAs(ColorSettings o) => Red.SameAs(o.Red) && Green.SameAs(o.Green) && Blue.SameAs(o.Blue);
    public bool SameAs(ColorSettings o) => SameGammaAs(o) && Math.Abs(Vibrance - o.Vibrance) < 0.01 && Hue == o.Hue;

    public static ColorSettings Lerp(ColorSettings a, ColorSettings b, double t)
    {
        // Interpolate hue along the shortest arc so 350° → 10° doesn't sweep the whole wheel.
        double delta = ((b.Hue - a.Hue + 540) % 360) - 180;
        int hue = (int)Math.Round(a.Hue + delta * t);
        return new ColorSettings
        {
            Red = ChannelValues.Lerp(a.Red, b.Red, t),
            Green = ChannelValues.Lerp(a.Green, b.Green, t),
            Blue = ChannelValues.Lerp(a.Blue, b.Blue, t),
            Vibrance = a.Vibrance + (b.Vibrance - a.Vibrance) * t,
            Hue = ((hue % 360) + 360) % 360,
        };
    }

    public string Describe()
    {
        var parts = new List<string>();
        if (Red.SameAs(Green) && Green.SameAs(Blue))
        {
            if (Math.Abs(Red.Brightness - 50) > 0.01) parts.Add($"Brightness {Red.Brightness:0}%");
            if (Math.Abs(Red.Contrast - 50) > 0.01) parts.Add($"Contrast {Red.Contrast:0}%");
            if (Math.Abs(Red.Gamma - 1) > 0.001) parts.Add($"Gamma {Red.Gamma:0.00}");
        }
        else parts.Add("Per-channel curves");
        if (Math.Abs(Vibrance - 50) > 0.01) parts.Add($"Vibrance {Vibrance:0}%");
        if (Hue != 0) parts.Add($"Hue {Hue}°");
        return parts.Count == 0 ? "Neutral (driver defaults)" : string.Join(" · ", parts);
    }
}

/// <summary>Starting points users can apply to a profile with one click.</summary>
public sealed record ColorTemplate(string Name, string Description, Func<ColorSettings> Create)
{
    static ColorSettings Uniform(double b, double c, double g, double vib, int hue = 0)
    {
        var s = new ColorSettings { Vibrance = vib, Hue = hue };
        foreach (var ch in new[] { s.Red, s.Green, s.Blue }) { ch.Brightness = b; ch.Contrast = c; ch.Gamma = g; }
        return s;
    }

    public static readonly IReadOnlyList<ColorTemplate> All =
    [
        new("Neutral", "Driver defaults. Nothing changed.", () => ColorSettings.Neutral),
        new("Competitive vivid", "Punchy colors that make enemies pop.", () => Uniform(52, 65, 1.10, 75)),
        new("Shadow lift", "Raises dark areas to spot players in shadows.", () => Uniform(58, 50, 1.35, 62)),
        new("Night ops", "Strong shadow lift for very dark maps.", () => Uniform(65, 45, 1.60, 60)),
        new("Cinematic", "Slightly richer contrast, natural saturation.", () => Uniform(48, 70, 0.95, 56)),
        new("Soft & calm", "Gentler image for long sessions.", () => Uniform(47, 38, 1.00, 45)),
        new("Warm", "Warmer white point, easier on the eyes at night.", () =>
        {
            var s = Uniform(50, 50, 1.0, 52);
            s.Blue.Brightness = 30; s.Blue.Gamma = 0.85; s.Green.Gamma = 0.95;
            return s;
        }),
        new("Cool", "Cooler, crisper whites.", () =>
        {
            var s = Uniform(50, 50, 1.0, 52);
            s.Red.Brightness = 38; s.Red.Gamma = 0.92;
            return s;
        }),
        new("Grayscale", "Removes all color (needs vibrance support).", () => Uniform(50, 50, 1.0, 0)),
    ];
}
