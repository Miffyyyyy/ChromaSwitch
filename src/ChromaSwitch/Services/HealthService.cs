using ChromaSwitch.Core;
using Microsoft.Win32;

namespace ChromaSwitch.Services;

public enum HealthLevel { Ok, Info, Warning, Error }

public sealed record HealthItem(HealthLevel Level, string Title, string Detail, string? ActionLabel = null, Action? Action = null);

/// <summary>Checks drivers, vendor tools and Windows settings, and suggests fixes.</summary>
public static class HealthService
{
    public const string NvcpStoreUri = "ms-windows-store://pdp/?productid=9NF8H0H7WMLT";
    public const string NvcpWebUri = "https://apps.microsoft.com/detail/9NF8H0H7WMLT";
    public const string NvidiaDriverUri = "https://www.nvidia.com/en-us/drivers/";
    public const string AmdDriverUri = "https://www.amd.com/en/support/download/drivers.html";
    public const string IntelDriverUri = "https://www.intel.com/content/www/us/en/support/detect.html";
    const string NvcpAumid = "NVIDIACorp.NVIDIAControlPanel_56jybvy8sckqj!NVIDIACorp.NVIDIAControlPanel";
    static readonly string LegacyNvcp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "Control Panel Client", "nvcplui.exe");

    public static bool IsNvcpInstalled()
    {
        if (File.Exists(LegacyNvcp)) return true;
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
            return k?.GetSubKeyNames().Any(n => n.StartsWith("NVIDIACorp.NVIDIAControlPanel_", StringComparison.OrdinalIgnoreCase)) == true;
        }
        catch { return false; }
    }

    public static void OpenNvcp()
    {
        if (File.Exists(LegacyNvcp)) { Shell.Open(LegacyNvcp); return; }
        try { System.Diagnostics.Process.Start("explorer.exe", $"shell:AppsFolder\\{NvcpAumid}"); }
        catch (Exception ex) { Logger.Error("Could not open NVIDIA Control Panel", ex); }
    }

    public static void GetNvcp()
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(NvcpStoreUri) { UseShellExecute = true }); }
        catch { Shell.Open(NvcpWebUri); }
    }

    public static List<HealthItem> Run(ColorEngine engine, Action enableSoftwareSaturation, Action unlockGamma, Action? importNvcp = null)
    {
        var items = new List<HealthItem>();
        var gpus = DisplayManager.EnumerateGpus();
        bool hasNvidia = gpus.Any(g => g.Vendor == GpuVendor.Nvidia);
        bool hasAmd = gpus.Any(g => g.Vendor == GpuVendor.Amd);
        bool hasIntel = gpus.Any(g => g.Vendor == GpuVendor.Intel);

        if (gpus.Count == 0)
            items.Add(new(HealthLevel.Warning, "No graphics adapter reported", "Windows didn't list a display adapter. Brightness, contrast and gamma may still work."));

        // ── NVIDIA ──
        if (hasNvidia)
        {
            if (!engine.Nvidia.Available)
                items.Add(new(HealthLevel.Error, "NVIDIA driver not detected",
                    $"An NVIDIA GPU is present but the driver API isn't available ({engine.Nvidia.Status}). Install the latest GeForce/Studio driver to unlock Digital Vibrance and Hue.",
                    "Download driver", () => Shell.Open(NvidiaDriverUri)));
            else
                items.Add(new(HealthLevel.Ok, "NVIDIA driver connected",
                    $"{engine.Nvidia.Status}. Digital Vibrance and Hue use the same driver controls as the NVIDIA Control Panel."));

            var nvidiaScreens = engine.States.Where(s => ReferenceEquals(s.Vendor, engine.Nvidia)).ToList();
            var onCurve = nvidiaScreens.Where(s => !s.NvcpGamma).ToList();
            if (engine.AnyNvcpGamma && onCurve.Count == 0)
                items.Add(new(HealthLevel.Ok, nvidiaScreens.Count > 1 ? $"All colors use NVIDIA's own controls on all {nvidiaScreens.Count} monitors" : "All colors use NVIDIA's own controls",
                    "Brightness, contrast, gamma, vibrance and hue are set through the NVIDIA Control Panel's own settings, per monitor: no Windows layer, no extra latency, and NVCP shows the same values."));
            else if (engine.Nvidia.Available && onCurve.Count > 0)
                items.Add(new(HealthLevel.Info, $"Brightness/contrast/gamma use Windows on {string.Join(", ", onCurve.Select(s => s.Display.Label))}",
                    (onCurve.Any(s => s.Display.IsHdr) ? "HDR is on there, and NVIDIA's desktop color doesn't apply in HDR. " : "ChromaSwitch couldn't safely confirm which NVIDIA Control Panel monitor that is, so it uses Windows' color curve instead of risking the wrong screen. ") +
                    "Vibrance and hue still use NVIDIA's controls."));

            if (!IsNvcpInstalled())
                items.Add(new(HealthLevel.Warning, "NVIDIA Control Panel isn't installed",
                    "ChromaSwitch drives the GPU directly, but install the NVIDIA Control Panel first: it's the official tool for resetting desktop color, color depth and output range, and NVIDIA support expects it.",
                    "Get it from Microsoft Store", GetNvcp));
            else
                items.Add(new(HealthLevel.Ok, "NVIDIA Control Panel installed", "Available for driver-level settings outside ChromaSwitch.", "Open", OpenNvcp));

            if (!engine.AnyNvcpGamma && NvcpImport.HasCustomSettings())
                items.Add(new(HealthLevel.Warning, "NVIDIA Control Panel has its own color adjustments",
                    "They stack with ChromaSwitch. Move them into your Default profile, then click Restore Defaults in NVCP's 'Adjust desktop color settings'.",
                    importNvcp != null ? "Move into ChromaSwitch" : "Open NVIDIA Control Panel", importNvcp ?? OpenNvcp));
        }

        // ── AMD ──
        if (hasAmd)
        {
            if (!engine.Amd.Available)
                items.Add(new(HealthLevel.Warning, "AMD Software not detected",
                    $"Install AMD Software: Adrenalin Edition to unlock Saturation (vibrance) and Hue. ({engine.Amd.Status})",
                    "Download AMD Software", () => Shell.Open(AmdDriverUri)));
            else
                items.Add(new(HealthLevel.Ok, "AMD driver connected", $"{engine.Amd.Status}. Saturation and Hue use AMD's display color controls."));
        }

        // ── Intel / others ──
        bool lacksVibrance = engine.States.Any(s => !s.NativeVibrance);
        if (hasIntel || (lacksVibrance && !hasNvidia && !hasAmd))
        {
            if (!engine.AnyNativeVibrance)
            {
                if (engine.SoftwareSaturationEnabled)
                    items.Add(new(HealthLevel.Ok, "Software saturation active",
                        "Your GPU has no public vibrance control, so ChromaSwitch uses Windows' full-screen color filter. It applies to all monitors at once."));
                else
                    items.Add(new(HealthLevel.Info, "Vibrance needs software saturation on this GPU",
                        "Intel and some other GPUs don't expose a vibrance API. Brightness, contrast and gamma work natively; turn on software saturation for vibrance and hue (applies to all monitors, slight overhead in borderless games).",
                        "Enable software saturation", enableSoftwareSaturation));
                if (hasIntel)
                    items.Add(new(HealthLevel.Info, "Keep Intel graphics drivers current",
                        "Use Intel's driver assistant to install the latest graphics driver.", "Intel driver assistant", () => Shell.Open(IntelDriverUri)));
            }
            else if (lacksVibrance)
            {
                var names = string.Join(", ", engine.States.Where(s => !s.NativeVibrance).Select(s => s.Display.Label));
                items.Add(new(HealthLevel.Info, "Some monitors have no vibrance control",
                    $"{names} is driven by a GPU without a vibrance API (common on laptops with an integrated GPU). Brightness, contrast and gamma still apply."));
            }
        }

        // ── Gamma range (only matters for monitors that use the Windows curve) ──
        var limited = engine.States.Where(s => s.Gamma == GammaResult.Limited).ToList();
        bool unlocked = GammaController.IsRangeUnlocked();
        bool usesWindowsCurve = engine.States.Any(s => !s.NvcpGamma && !s.Display.IsHdr);
        if (!usesWindowsCurve) { }
        else if (limited.Count > 0)
            items.Add(new(HealthLevel.Warning, "Windows is softening your gamma settings",
                $"Windows limits how far brightness/contrast/gamma can go and applied {limited.Min(s => s.GammaStrength):P0} of the current profile. Unlocking the full range needs administrator approval once; you may need to sign out afterwards.",
                "Unlock full range", unlockGamma));
        else if (!unlocked)
            items.Add(new(HealthLevel.Info, "Extended gamma range is locked",
                "Normal adjustments work fine. Very strong values may be softened by Windows until you unlock the full range (one-time admin approval).",
                "Unlock full range", unlockGamma));
        else
            items.Add(new(HealthLevel.Ok, "Full gamma range unlocked", "Strong brightness, contrast and gamma values are applied as set."));

        var failed = engine.States.Where(s => s.Gamma == GammaResult.Failed && !s.Display.IsHdr).ToList();
        if (failed.Count > 0)
            items.Add(new(HealthLevel.Error, "Gamma could not be applied",
                $"Windows refused gamma changes on {string.Join(", ", failed.Select(s => s.Display.Label))}. This happens with some DisplayLink/virtual adapters and remote desktop sessions."));

        // ── HDR ──
        foreach (var hdr in engine.States.Where(s => s.Display.IsHdr))
            items.Add(new(HealthLevel.Warning, $"HDR is on for {hdr.Display.Label}",
                "Windows ignores brightness/contrast/gamma ramps while HDR is on, so only vibrance and hue apply to this monitor. Turn HDR off in Windows display settings to use the full profile.",
                "Display settings", () => Shell.Open("ms-settings:display")));

        return items;
    }
}
