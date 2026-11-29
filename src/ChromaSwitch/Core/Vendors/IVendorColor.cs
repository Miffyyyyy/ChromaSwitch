namespace ChromaSwitch.Core.Vendors;

/// <summary>Driver-level saturation / hue control for one GPU vendor.</summary>
public interface IVendorColor : IDisposable
{
    string VendorName { get; }
    bool Available { get; }
    /// <summary>Short status for the System page (driver version, error reason…).</summary>
    string Status { get; }

    /// <summary>Re-enumerates displays after a topology change.</summary>
    void Refresh();

    bool SupportsVibrance(string gdiName);
    bool SupportsHue(string gdiName);

    /// <summary>Vibrance as NVCP-style percent (0–100, 50 = default).</summary>
    double? GetVibrance(string gdiName);
    bool SetVibrance(string gdiName, double percent);

    int? GetHue(string gdiName);
    bool SetHue(string gdiName, int degrees);
}

internal static class VendorMath
{
    /// <summary>Maps 0–100 % (50 = default) onto a driver range that has its own default.</summary>
    public static int ToLevel(double percent, int min, int def, int max)
    {
        percent = Math.Clamp(percent, 0, 100);
        double v = percent >= 50
            ? def + (percent - 50) / 50.0 * (max - def)
            : def - (50 - percent) / 50.0 * (def - min);
        return (int)Math.Round(Math.Clamp(v, Math.Min(min, max), Math.Max(min, max)));
    }

    public static double ToPercent(int level, int min, int def, int max)
    {
        if (level >= def) return max == def ? 50 : 50 + (level - def) * 50.0 / (max - def);
        return def == min ? 50 : 50 - (def - level) * 50.0 / (def - min);
    }
}
