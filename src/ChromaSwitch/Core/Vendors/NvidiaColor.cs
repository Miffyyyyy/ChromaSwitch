using System.Runtime.InteropServices;
using System.Text;
using ChromaSwitch.Services;

namespace ChromaSwitch.Core.Vendors;

/// <summary>
/// Digital Vibrance and Hue through NVAPI — the same driver calls the NVIDIA Control Panel uses.
/// Functions are resolved through nvapi_QueryInterface so no NVIDIA SDK is required.
/// </summary>
public sealed class NvidiaColor : IVendorColor
{
    const int NVAPI_OK = 0;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr QueryInterfaceFn(uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int InitializeFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int UnloadFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int EnumDisplayFn(int index, out IntPtr handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DisplayNameFn(IntPtr handle, StringBuilder name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int InfoFn(IntPtr handle, uint outputId, [In, Out] int[] info);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int SetLevelFn(IntPtr handle, uint outputId, int level);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DriverVersionFn(out uint version, StringBuilder branch);

    readonly object _gate = new();
    readonly IntPtr _lib;
    readonly EnumDisplayFn? _enum;
    readonly DisplayNameFn? _name;
    readonly InfoFn? _getDvc, _getDvcEx, _setDvcEx, _getHue;
    readonly SetLevelFn? _setDvc, _setHue;
    readonly UnloadFn? _unload;
    readonly Dictionary<string, IntPtr> _handles = new(StringComparer.OrdinalIgnoreCase);

    public string VendorName => "NVIDIA";
    public bool Available { get; }
    public string Status { get; private set; } = "Not loaded";
    public string? DriverVersion { get; }

    public NvidiaColor()
    {
        try
        {
            if (!NativeLibrary.TryLoad("nvapi64.dll", out _lib))
            {
                Status = "NVIDIA driver (nvapi64.dll) not found";
                return;
            }
            var qiPtr = NativeLibrary.GetExport(_lib, "nvapi_QueryInterface");
            var qi = Marshal.GetDelegateForFunctionPointer<QueryInterfaceFn>(qiPtr);

            T? Get<T>(uint id) where T : Delegate
            {
                var p = qi(id);
                return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(p);
            }

            var init = Get<InitializeFn>(0x0150E828);
            if (init == null || init() != NVAPI_OK)
            {
                Status = "NVAPI failed to initialize";
                return;
            }
            _unload = Get<UnloadFn>(0xD22BDD7E);
            _enum = Get<EnumDisplayFn>(0x9ABDD40D);
            _name = Get<DisplayNameFn>(0x22A78B05);
            _getDvc = Get<InfoFn>(0x4085DE45);
            _setDvc = Get<SetLevelFn>(0x172409B4);
            _getDvcEx = Get<InfoFn>(0x0E45002D);
            _setDvcEx = Get<InfoFn>(0x4A82C2B1);
            _getHue = Get<InfoFn>(0x95B64341);
            _setHue = Get<SetLevelFn>(0xF5A0F22C);

            var drv = Get<DriverVersionFn>(0x2926AAAD);
            if (drv != null)
            {
                var branch = new StringBuilder(64);
                if (drv(out var v, branch) == NVAPI_OK) DriverVersion = $"{v / 100}.{v % 100:00}";
            }

            Available = _enum != null && _name != null;
            Refresh();
            Status = Available ? $"Driver {DriverVersion ?? "?"} · {_handles.Count} display(s)" : "NVAPI incomplete";
            Logger.Info($"NVAPI ready: {Status}");
        }
        catch (Exception ex)
        {
            Status = "NVAPI error: " + ex.Message;
            Logger.Error("NVAPI init failed", ex);
        }
    }

    public void Refresh()
    {
        if (_enum == null || _name == null) return;
        lock (_gate)
        {
            _handles.Clear();
            for (int i = 0; i < 16; i++)
            {
                if (_enum(i, out var h) != NVAPI_OK) break;
                var sb = new StringBuilder(64);
                if (_name(h, sb) == NVAPI_OK && sb.Length > 0) _handles[sb.ToString()] = h;
            }
            if (Available) Status = $"Driver {DriverVersion ?? "?"} · {_handles.Count} display(s)";
        }
    }

    bool TryHandle(string gdi, out IntPtr h) { lock (_gate) return _handles.TryGetValue(gdi, out h); }

    public int DisplayCount { get { lock (_gate) return _handles.Count; } }

    public bool SupportsVibrance(string gdi) => TryHandle(gdi, out _) && (_setDvcEx != null || _setDvc != null);
    public bool SupportsHue(string gdi) => TryHandle(gdi, out _) && _setHue != null;

    // NV_DISPLAY_DVC_INFO_EX { version, current, min, max, default }
    int[]? ReadDvcEx(IntPtr h)
    {
        if (_getDvcEx == null) return null;
        var info = new int[5];
        info[0] = 20 | (1 << 16);
        return _getDvcEx(h, 0, info) == NVAPI_OK ? info : null;
    }

    // NV_DISPLAY_DVC_INFO { version, current, min, max }
    int[]? ReadDvc(IntPtr h)
    {
        if (_getDvc == null) return null;
        var info = new int[4];
        info[0] = 16 | (1 << 16);
        return _getDvc(h, 0, info) == NVAPI_OK ? info : null;
    }

    public double? GetVibrance(string gdi)
    {
        if (!TryHandle(gdi, out var h)) return null;
        lock (_gate)
        {
            try
            {
                var ex = ReadDvcEx(h);
                if (ex != null) return VendorMath.ToPercent(ex[1], ex[2], ex[4], ex[3]);
                var legacy = ReadDvc(h);
                if (legacy != null) return 50 + legacy[1] * 50.0 / Math.Max(1, legacy[3]);
            }
            catch (Exception e) { Logger.Error("GetVibrance failed", e); }
            return null;
        }
    }

    public bool SetVibrance(string gdi, double percent)
    {
        if (!TryHandle(gdi, out var h)) return false;
        lock (_gate)
        {
            try
            {
                var ex = ReadDvcEx(h);
                if (ex != null && _setDvcEx != null)
                {
                    int level = VendorMath.ToLevel(percent, ex[2], ex[4], ex[3]);
                    if (ex[1] == level) return true;
                    ex[1] = level;
                    if (_setDvcEx(h, 0, ex) == NVAPI_OK) return true;
                }
                var legacy = ReadDvc(h);
                if (legacy != null && _setDvc != null)
                {
                    // Legacy range: 0 = default (50 %) … max = 100 %; it cannot desaturate.
                    int level = percent <= 50 ? 0 : (int)Math.Round((percent - 50) / 50.0 * legacy[3]);
                    return _setDvc(h, 0, level) == NVAPI_OK;
                }
            }
            catch (Exception e) { Logger.Error("SetVibrance failed", e); }
            return false;
        }
    }

    /// <summary>Raw driver vibrance level (DVC-Ex units), used to tell identical monitors apart.</summary>
    public int? GetVibranceLevel(string gdi)
    {
        if (!TryHandle(gdi, out var h)) return null;
        lock (_gate)
        {
            try { return ReadDvcEx(h)?[1]; }
            catch { return null; }
        }
    }

    public bool SetVibranceLevel(string gdi, int level)
    {
        if (_setDvcEx == null || !TryHandle(gdi, out var h)) return false;
        lock (_gate)
        {
            try
            {
                var ex = ReadDvcEx(h);
                if (ex == null || level < ex[2] || level > ex[3]) return false;
                ex[1] = level;
                return _setDvcEx(h, 0, ex) == NVAPI_OK;
            }
            catch { return false; }
        }
    }

    public int? GetHue(string gdi)
    {
        if (_getHue == null || !TryHandle(gdi, out var h)) return null;
        lock (_gate)
        {
            try
            {
                var info = new int[3];
                info[0] = 12 | (1 << 16);
                return _getHue(h, 0, info) == NVAPI_OK ? info[1] : null;
            }
            catch (Exception e) { Logger.Error("GetHue failed", e); return null; }
        }
    }

    public bool SetHue(string gdi, int degrees)
    {
        if (_setHue == null || !TryHandle(gdi, out var h)) return false;
        lock (_gate)
        {
            try { return _setHue(h, 0, ((degrees % 360) + 360) % 360) == NVAPI_OK; }
            catch (Exception e) { Logger.Error("SetHue failed", e); return false; }
        }
    }

    public void Dispose()
    {
        try { _unload?.Invoke(); } catch { }
    }
}
