using ChromaSwitch.Interop;
using ChromaSwitch.Services;

namespace ChromaSwitch.Core.Vendors;

/// <summary>
/// Universal saturation / hue fallback using the Windows Magnification API full-screen color
/// matrix. Works on any GPU (Intel, virtual, laptops driven by an iGPU) but applies to every
/// monitor at once and makes Windows composite the desktop. Must be used from the UI thread.
/// </summary>
public sealed class SoftwareColor : IDisposable
{
    bool _initialized, _failed;
    double _vibrance = 50;
    int _hue;

    public bool IsActive { get; private set; }

    bool EnsureInit()
    {
        if (_initialized) return true;
        if (_failed) return false;
        try
        {
            _initialized = Native.MagInitialize();
            if (!_initialized) { _failed = true; Logger.Warn("MagInitialize failed — software saturation unavailable"); }
        }
        catch (Exception ex) { _failed = true; Logger.Error("Magnification API unavailable", ex); }
        return _initialized;
    }

    public bool Apply(double vibrancePercent, int hueDegrees)
    {
        if (Math.Abs(vibrancePercent - 50) < 0.01 && hueDegrees % 360 == 0) { Reset(); return true; }
        if (IsActive && Math.Abs(_vibrance - vibrancePercent) < 0.01 && _hue == hueDegrees) return true;
        if (!EnsureInit()) return false;

        var effect = new Native.MAGCOLOREFFECT { transform = BuildMatrix(vibrancePercent, hueDegrees) };
        bool ok = Native.MagSetFullscreenColorEffect(ref effect);
        if (ok) { IsActive = true; _vibrance = vibrancePercent; _hue = hueDegrees; }
        else Logger.Warn("MagSetFullscreenColorEffect failed");
        return ok;
    }

    public void Reset()
    {
        if (!IsActive || !_initialized) return;
        var effect = new Native.MAGCOLOREFFECT { transform = BuildMatrix(50, 0) };
        Native.MagSetFullscreenColorEffect(ref effect);
        IsActive = false; _vibrance = 50; _hue = 0;
    }

    /// <summary>Builds a 5×5 row-vector color matrix (saturation × hue rotation).</summary>
    public static float[] BuildMatrix(double vibrancePercent, int hueDegrees)
    {
        // 0 % → greyscale, 50 % → identity, 100 % → double saturation.
        double s = vibrancePercent <= 50 ? vibrancePercent / 50.0 : 1 + (vibrancePercent - 50) / 50.0;
        const double lr = 0.2126, lg = 0.7152, lb = 0.0722;

        // Column-vector saturation matrix: out = S · in
        double[,] S =
        {
            { lr * (1 - s) + s, lg * (1 - s),     lb * (1 - s) },
            { lr * (1 - s),     lg * (1 - s) + s, lb * (1 - s) },
            { lr * (1 - s),     lg * (1 - s),     lb * (1 - s) + s },
        };

        double t = hueDegrees * Math.PI / 180.0, a = Math.Cos(t), b = Math.Sin(t);
        double[,] H =
        {
            { 0.213 + a * 0.787 - b * 0.213, 0.715 - a * 0.715 - b * 0.715, 0.072 - a * 0.072 + b * 0.928 },
            { 0.213 - a * 0.213 + b * 0.143, 0.715 + a * 0.285 + b * 0.140, 0.072 - a * 0.072 - b * 0.283 },
            { 0.213 - a * 0.213 - b * 0.787, 0.715 - a * 0.715 + b * 0.715, 0.072 + a * 0.928 + b * 0.072 },
        };

        var C = new double[3, 3];
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 3; c++)
                for (int k = 0; k < 3; k++)
                    C[r, c] += H[r, k] * S[k, c];

        // The magnifier uses row vectors (out = in · M), so transpose into the 5×5.
        var m = new float[25];
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 3; c++)
                m[r * 5 + c] = (float)C[c, r];
        m[3 * 5 + 3] = 1f;
        m[4 * 5 + 4] = 1f;
        return m;
    }

    public void Dispose()
    {
        try
        {
            Reset();
            if (_initialized) Native.MagUninitialize();
        }
        catch { }
        _initialized = false;
    }
}
