using ChromaSwitch.Interop;
using ChromaSwitch.Services;
using Microsoft.Win32;

namespace ChromaSwitch.Core;

public enum GammaResult { Applied, Limited, Failed }

/// <summary>Reads and writes per-monitor gamma ramps (works on every GPU vendor).</summary>
public static class GammaController
{
    const string IcmKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ICM";

    /// <summary>
    /// Applies a ramp. Windows rejects ramps that stray far from a straight line unless the
    /// extended range is unlocked; in that case the strongest accepted blend is applied and
    /// <see cref="GammaResult.Limited"/> is returned with the strength that made it through.
    /// </summary>
    public static GammaResult Apply(string gdiName, ushort[] ramp, out ushort[] applied, out double strength)
    {
        applied = ramp;
        strength = 1;
        var hdc = Native.CreateDC(gdiName, null, null, IntPtr.Zero);
        if (hdc == IntPtr.Zero)
        {
            Logger.Warn($"CreateDC failed for {gdiName}");
            return GammaResult.Failed;
        }
        try
        {
            if (Native.SetDeviceGammaRamp(hdc, ramp)) return GammaResult.Applied;

            // Binary-search the largest accepted blend toward identity.
            double lo = 0, hi = 1;
            ushort[]? best = null;
            for (int i = 0; i < 7; i++)
            {
                double mid = (lo + hi) / 2;
                var candidate = GammaMath.BlendTowardIdentity(ramp, mid);
                if (Native.SetDeviceGammaRamp(hdc, candidate)) { lo = mid; best = candidate; }
                else hi = mid;
            }
            if (best != null)
            {
                Native.SetDeviceGammaRamp(hdc, best);
                applied = best;
                strength = lo;
                return GammaResult.Limited;
            }
            return GammaResult.Failed;
        }
        finally { Native.DeleteDC(hdc); }
    }

    public static ushort[]? Read(string gdiName)
    {
        var hdc = Native.CreateDC(gdiName, null, null, IntPtr.Zero);
        if (hdc == IntPtr.Zero) return null;
        try
        {
            var ramp = new ushort[GammaMath.RampSize * 3];
            return Native.GetDeviceGammaRamp(hdc, ramp) ? ramp : null;
        }
        finally { Native.DeleteDC(hdc); }
    }

    /// <summary>Whether Windows' extended gamma range (GdiIcmGammaRange = 256) is enabled.</summary>
    public static bool IsRangeUnlocked()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(IcmKey);
            return k?.GetValue("GdiIcmGammaRange") is int v && v >= 256;
        }
        catch { return false; }
    }

    /// <summary>Sets GdiIcmGammaRange = 256 through an elevated reg.exe (shows a UAC prompt).</summary>
    public static bool UnlockRange()
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "reg.exe"),
                Arguments = $"add \"HKLM\\{IcmKey}\" /v GdiIcmGammaRange /t REG_DWORD /d 256 /f",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden,
            };
            using var p = System.Diagnostics.Process.Start(psi);
            p?.WaitForExit(15000);
            bool ok = IsRangeUnlocked();
            Logger.Info($"Gamma range unlock requested → {(ok ? "unlocked" : "not changed")}");
            return ok;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Logger.Info("Gamma range unlock cancelled at UAC prompt");
            return false;
        }
        catch (Exception ex)
        {
            Logger.Error("Gamma range unlock failed", ex);
            return false;
        }
    }
}
