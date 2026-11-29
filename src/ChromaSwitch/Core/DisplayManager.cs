using System.Runtime.InteropServices;
using ChromaSwitch.Interop;
using ChromaSwitch.Services;

namespace ChromaSwitch.Core;

public enum GpuVendor { Unknown, Nvidia, Amd, Intel, Other }

public sealed class DisplayInfo
{
    /// <summary>GDI device name such as \\.\DISPLAY1 (can change between boots).</summary>
    public string GdiName { get; init; } = "";
    /// <summary>Stable identifier (monitor device path, falls back to EDID ids).</summary>
    public string Id { get; init; } = "";
    public string FriendlyName { get; init; } = "";
    public string AdapterName { get; init; } = "";
    public GpuVendor Vendor { get; init; }
    public bool IsPrimary { get; init; }
    public bool IsHdr { get; init; }
    public bool HdrSupported { get; init; }
    public Native.RECT Bounds { get; init; }

    public string ShortGdiName => GdiName.Replace(@"\\.\", "");
    public string Label => string.IsNullOrWhiteSpace(FriendlyName) ? ShortGdiName : FriendlyName;
    public string DisplayNumber => new string(ShortGdiName.Where(char.IsDigit).ToArray());
}

public sealed class GpuInfo
{
    public string Name { get; init; } = "";
    public GpuVendor Vendor { get; init; }
    public string PnpId { get; init; } = "";
}

/// <summary>Enumerates active monitors with friendly names, stable ids, GPU and HDR state.</summary>
public static class DisplayManager
{
    public static GpuVendor VendorFromPnp(string? deviceId)
    {
        if (string.IsNullOrEmpty(deviceId)) return GpuVendor.Unknown;
        var id = deviceId.ToUpperInvariant();
        if (id.Contains("VEN_10DE")) return GpuVendor.Nvidia;
        if (id.Contains("VEN_1002") || id.Contains("VEN_1022")) return GpuVendor.Amd;
        if (id.Contains("VEN_8086")) return GpuVendor.Intel;
        return GpuVendor.Other;
    }

    public static List<GpuInfo> EnumerateGpus()
    {
        var list = new List<GpuInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dd = new Native.DISPLAY_DEVICE { cb = Marshal.SizeOf<Native.DISPLAY_DEVICE>() };
        for (uint i = 0; Native.EnumDisplayDevices(null, i, ref dd, 0); i++)
        {
            var key = dd.DeviceString + "|" + dd.DeviceID;
            if (!string.IsNullOrWhiteSpace(dd.DeviceString) && seen.Add(key) && !dd.DeviceID.StartsWith("ROOT", StringComparison.OrdinalIgnoreCase))
                list.Add(new GpuInfo { Name = dd.DeviceString.Trim(), Vendor = VendorFromPnp(dd.DeviceID), PnpId = dd.DeviceID });
            dd.cb = Marshal.SizeOf<Native.DISPLAY_DEVICE>();
        }
        return list;
    }

    public static List<DisplayInfo> Enumerate()
    {
        var result = new List<DisplayInfo>();
        try
        {
            // 1. Adapter info per GDI device via EnumDisplayDevices.
            var adapters = new Dictionary<string, (string name, string pnp, bool primary)>(StringComparer.OrdinalIgnoreCase);
            var dd = new Native.DISPLAY_DEVICE { cb = Marshal.SizeOf<Native.DISPLAY_DEVICE>() };
            for (uint i = 0; Native.EnumDisplayDevices(null, i, ref dd, 0); i++)
            {
                if ((dd.StateFlags & Native.DISPLAY_DEVICE_ATTACHED_TO_DESKTOP) != 0)
                    adapters[dd.DeviceName] = (dd.DeviceString, dd.DeviceID, (dd.StateFlags & Native.DISPLAY_DEVICE_PRIMARY_DEVICE) != 0);
                dd.cb = Marshal.SizeOf<Native.DISPLAY_DEVICE>();
            }

            // 2. Friendly names / stable ids / HDR via QueryDisplayConfig.
            var meta = new Dictionary<string, (string friendly, string id, bool hdr, bool hdrSupported)>(StringComparer.OrdinalIgnoreCase);
            if (Native.GetDisplayConfigBufferSizes(Native.QDC_ONLY_ACTIVE_PATHS, out var pathCount, out var modeCount) == 0)
            {
                var paths = new Native.DISPLAYCONFIG_PATH_INFO[pathCount];
                var modes = new Native.DISPLAYCONFIG_MODE_INFO[modeCount];
                if (Native.QueryDisplayConfig(Native.QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) == 0)
                {
                    for (int p = 0; p < pathCount; p++)
                    {
                        var path = paths[p];
                        var src = new Native.DISPLAYCONFIG_SOURCE_DEVICE_NAME();
                        src.header.type = Native.DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME;
                        src.header.size = (uint)Marshal.SizeOf<Native.DISPLAYCONFIG_SOURCE_DEVICE_NAME>();
                        src.header.adapterId = path.sourceInfo.adapterId;
                        src.header.id = path.sourceInfo.id;
                        if (Native.DisplayConfigGetDeviceInfo(ref src) != 0) continue;

                        var tgt = new Native.DISPLAYCONFIG_TARGET_DEVICE_NAME();
                        tgt.header.type = Native.DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME;
                        tgt.header.size = (uint)Marshal.SizeOf<Native.DISPLAYCONFIG_TARGET_DEVICE_NAME>();
                        tgt.header.adapterId = path.targetInfo.adapterId;
                        tgt.header.id = path.targetInfo.id;
                        string friendly = "", id = "";
                        if (Native.DisplayConfigGetDeviceInfo(ref tgt) == 0)
                        {
                            friendly = tgt.monitorFriendlyDeviceName ?? "";
                            id = !string.IsNullOrEmpty(tgt.monitorDevicePath)
                                ? tgt.monitorDevicePath
                                : $"EDID-{tgt.edidManufactureId:X4}-{tgt.edidProductCodeId:X4}-{tgt.connectorInstance}";
                        }

                        var adv = new Native.DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO();
                        adv.header.type = Native.DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO;
                        adv.header.size = (uint)Marshal.SizeOf<Native.DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO>();
                        adv.header.adapterId = path.targetInfo.adapterId;
                        adv.header.id = path.targetInfo.id;
                        bool hdr = false, hdrSupported = false;
                        if (Native.DisplayConfigGetDeviceInfo(ref adv) == 0)
                        {
                            hdrSupported = (adv.value & 0x1) != 0;
                            hdr = (adv.value & 0x2) != 0;
                        }

                        // Cloned displays share a source; keep the first target.
                        if (!meta.ContainsKey(src.viewGdiDeviceName))
                            meta[src.viewGdiDeviceName] = (friendly, id, hdr, hdrSupported);
                    }
                }
            }

            // 3. Bounds + primary via the monitor list.
            var bounds = new Dictionary<string, Native.RECT>(StringComparer.OrdinalIgnoreCase);
            foreach (var screen in System.Windows.Forms.Screen.AllScreens)
                bounds[screen.DeviceName] = new Native.RECT { Left = screen.Bounds.Left, Top = screen.Bounds.Top, Right = screen.Bounds.Right, Bottom = screen.Bounds.Bottom };

            foreach (var (gdi, a) in adapters)
            {
                meta.TryGetValue(gdi, out var m);
                bounds.TryGetValue(gdi, out var b);
                result.Add(new DisplayInfo
                {
                    GdiName = gdi,
                    Id = string.IsNullOrEmpty(m.id) ? gdi : m.id,
                    FriendlyName = string.IsNullOrWhiteSpace(m.friendly) ? "" : m.friendly,
                    AdapterName = a.name,
                    Vendor = VendorFromPnp(a.pnp),
                    IsPrimary = a.primary,
                    IsHdr = m.hdr,
                    HdrSupported = m.hdrSupported,
                    Bounds = b,
                });
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Display enumeration failed", ex);
        }

        // Stable, predictable order: primary first then by display number.
        return result
            .OrderByDescending(d => d.IsPrimary)
            .ThenBy(d => int.TryParse(d.DisplayNumber, out var n) ? n : 99)
            .ToList();
    }

    /// <summary>GDI name of the monitor that contains most of the given window.</summary>
    public static string? GdiNameForWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;
        var mon = Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
        if (mon == IntPtr.Zero) return null;
        var mi = new Native.MONITORINFOEX { cbSize = Marshal.SizeOf<Native.MONITORINFOEX>() };
        return Native.GetMonitorInfo(mon, ref mi) ? mi.szDevice : null;
    }
}
