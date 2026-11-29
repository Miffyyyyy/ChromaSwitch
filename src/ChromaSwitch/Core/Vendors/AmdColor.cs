using System.Runtime.InteropServices;
using ChromaSwitch.Services;

namespace ChromaSwitch.Core.Vendors;

/// <summary>Saturation and Hue through AMD Display Library (ADL2), shipped with AMD Software (Adrenalin).</summary>
public sealed class AmdColor : IVendorColor
{
    const int ADL_OK = 0;
    const int ADL_DISPLAY_COLOR_HUE = 1 << 3;
    const int ADL_DISPLAY_COLOR_SATURATION = 1 << 2;
    const int ADL_DISPLAY_DISPLAYINFO_DISPLAYCONNECTED = 0x1;
    const int ADL_DISPLAY_DISPLAYINFO_DISPLAYMAPPED = 0x2;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr MallocCallback(int size);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int CreateFn(MallocCallback cb, int enumConnected, out IntPtr ctx);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DestroyFn(IntPtr ctx);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NumAdaptersFn(IntPtr ctx, out int count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int AdapterInfoFn(IntPtr ctx, IntPtr info, int size);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DisplayInfoFn(IntPtr ctx, int adapter, out int count, out IntPtr infos, int forceDetect);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int ColorGetFn(IntPtr ctx, int adapter, int display, int type, out int cur, out int def, out int min, out int max, out int step);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int ColorSetFn(IntPtr ctx, int adapter, int display, int type, int value);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    struct AdapterInfo
    {
        public int iSize; public int iAdapterIndex;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strUDID;
        public int iBusNumber; public int iDeviceNumber; public int iFunctionNumber; public int iVendorID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strAdapterName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strDisplayName;
        public int iPresent; public int iExist;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strDriverPath;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strDriverPathExt;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strPNPString;
        public int iOSDisplayIndex;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    struct DisplayInfo
    {
        public int iDisplayLogicalIndex; public int iDisplayPhysicalIndex; public int iDisplayLogicalAdapterIndex; public int iDisplayPhysicalAdapterIndex;
        public int iDisplayControllerIndex;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strDisplayManufacturerName;
        public int iDisplayType; public int iDisplayOutputType; public int iDisplayConnector; public int iDisplayInfoMask; public int iDisplayInfoValue;
    }

    // Keep the callback alive for the lifetime of the context.
    static readonly MallocCallback Malloc = size => Marshal.AllocCoTaskMem(size);

    readonly object _gate = new();
    readonly IntPtr _lib, _ctx;
    readonly DestroyFn? _destroy;
    readonly NumAdaptersFn? _numAdapters;
    readonly AdapterInfoFn? _adapterInfo;
    readonly DisplayInfoFn? _displayInfo;
    readonly ColorGetFn? _colorGet;
    readonly ColorSetFn? _colorSet;
    readonly Dictionary<string, List<(int adapter, int display)>> _targets = new(StringComparer.OrdinalIgnoreCase);

    public string VendorName => "AMD";
    public bool Available { get; }
    public string Status { get; private set; } = "Not loaded";

    public AmdColor()
    {
        try
        {
            if (!NativeLibrary.TryLoad("atiadlxx.dll", out _lib))
            {
                Status = "AMD Software (atiadlxx.dll) not found";
                return;
            }
            T? Get<T>(string name) where T : Delegate =>
                NativeLibrary.TryGetExport(_lib, name, out var p) ? Marshal.GetDelegateForFunctionPointer<T>(p) : null;

            var create = Get<CreateFn>("ADL2_Main_Control_Create");
            _destroy = Get<DestroyFn>("ADL2_Main_Control_Destroy");
            _numAdapters = Get<NumAdaptersFn>("ADL2_Adapter_NumberOfAdapters_Get");
            _adapterInfo = Get<AdapterInfoFn>("ADL2_Adapter_AdapterInfo_Get");
            _displayInfo = Get<DisplayInfoFn>("ADL2_Display_DisplayInfo_Get");
            _colorGet = Get<ColorGetFn>("ADL2_Display_Color_Get");
            _colorSet = Get<ColorSetFn>("ADL2_Display_Color_Set");

            if (create == null || create(Malloc, 1, out _ctx) != ADL_OK || _ctx == IntPtr.Zero)
            {
                Status = "ADL failed to initialize";
                return;
            }
            Available = _numAdapters != null && _adapterInfo != null && _displayInfo != null && _colorGet != null && _colorSet != null;
            Refresh();
            Status = Available ? $"ADL ready · {_targets.Count} display(s)" : "ADL incomplete";
            Logger.Info($"AMD ADL: {Status}");
        }
        catch (Exception ex)
        {
            Status = "ADL error: " + ex.Message;
            Logger.Error("ADL init failed", ex);
        }
    }

    public void Refresh()
    {
        if (!Available) return;
        lock (_gate)
        {
            _targets.Clear();
            try
            {
                if (_numAdapters!(_ctx, out int n) != ADL_OK || n <= 0) return;
                int size = Marshal.SizeOf<AdapterInfo>();
                var buffer = Marshal.AllocHGlobal(size * n);
                try
                {
                    // Zero the buffer and set iSize on each element as ADL expects.
                    for (int i = 0; i < size * n; i++) Marshal.WriteByte(buffer, i, 0);
                    for (int i = 0; i < n; i++) Marshal.WriteInt32(buffer + i * size, size);
                    if (_adapterInfo!(_ctx, buffer, size * n) != ADL_OK) return;

                    for (int i = 0; i < n; i++)
                    {
                        var ai = Marshal.PtrToStructure<AdapterInfo>(buffer + i * size);
                        if (string.IsNullOrEmpty(ai.strDisplayName)) continue;
                        if (_displayInfo!(_ctx, ai.iAdapterIndex, out int count, out var infos, 0) != ADL_OK || infos == IntPtr.Zero) continue;
                        try
                        {
                            int dsize = Marshal.SizeOf<DisplayInfo>();
                            for (int d = 0; d < count; d++)
                            {
                                var di = Marshal.PtrToStructure<DisplayInfo>(infos + d * dsize);
                                const int need = ADL_DISPLAY_DISPLAYINFO_DISPLAYCONNECTED | ADL_DISPLAY_DISPLAYINFO_DISPLAYMAPPED;
                                if ((di.iDisplayInfoValue & need) != need) continue;
                                if (di.iDisplayLogicalAdapterIndex != ai.iAdapterIndex) continue;
                                if (!_targets.TryGetValue(ai.strDisplayName, out var list)) _targets[ai.strDisplayName] = list = [];
                                if (!list.Contains((ai.iAdapterIndex, di.iDisplayLogicalIndex))) list.Add((ai.iAdapterIndex, di.iDisplayLogicalIndex));
                            }
                        }
                        finally { Marshal.FreeCoTaskMem(infos); }
                    }
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            catch (Exception ex) { Logger.Error("ADL refresh failed", ex); }
        }
    }

    bool TryTargets(string gdi, out List<(int adapter, int display)> list)
    {
        lock (_gate) return _targets.TryGetValue(gdi, out list!) && list.Count > 0;
    }

    bool Range(int adapter, int display, int type, out int cur, out int def, out int min, out int max)
    {
        cur = def = min = max = 0;
        try { return _colorGet!(_ctx, adapter, display, type, out cur, out def, out min, out max, out _) == ADL_OK && max > min; }
        catch { return false; }
    }

    public bool SupportsVibrance(string gdi) => Available && TryTargets(gdi, out var l) && Range(l[0].adapter, l[0].display, ADL_DISPLAY_COLOR_SATURATION, out _, out _, out _, out _);
    public bool SupportsHue(string gdi) => Available && TryTargets(gdi, out var l) && Range(l[0].adapter, l[0].display, ADL_DISPLAY_COLOR_HUE, out _, out _, out _, out _);

    public double? GetVibrance(string gdi)
    {
        if (!Available || !TryTargets(gdi, out var l)) return null;
        lock (_gate)
            return Range(l[0].adapter, l[0].display, ADL_DISPLAY_COLOR_SATURATION, out var cur, out var def, out var min, out var max)
                ? VendorMath.ToPercent(cur, min, def, max) : null;
    }

    public bool SetVibrance(string gdi, double percent)
    {
        if (!Available || !TryTargets(gdi, out var l)) return false;
        bool ok = true;
        lock (_gate)
        {
            foreach (var (a, d) in l)
            {
                if (!Range(a, d, ADL_DISPLAY_COLOR_SATURATION, out var cur, out var def, out var min, out var max)) { ok = false; continue; }
                int level = VendorMath.ToLevel(percent, min, def, max);
                if (level != cur) ok &= _colorSet!(_ctx, a, d, ADL_DISPLAY_COLOR_SATURATION, level) == ADL_OK;
            }
        }
        return ok;
    }

    public int? GetHue(string gdi)
    {
        if (!Available || !TryTargets(gdi, out var l)) return null;
        lock (_gate)
        {
            if (!Range(l[0].adapter, l[0].display, ADL_DISPLAY_COLOR_HUE, out var cur, out _, out _, out _)) return null;
            return ((cur % 360) + 360) % 360;
        }
    }

    public bool SetHue(string gdi, int degrees)
    {
        if (!Available || !TryTargets(gdi, out var l)) return false;
        // ADL hue ranges are typically narrow (e.g. -30…30); map to a signed angle and clamp.
        int signed = ((degrees % 360) + 360) % 360;
        if (signed > 180) signed -= 360;
        bool ok = true;
        lock (_gate)
        {
            foreach (var (a, d) in l)
            {
                if (!Range(a, d, ADL_DISPLAY_COLOR_HUE, out var cur, out _, out var min, out var max)) { ok = false; continue; }
                int level = Math.Clamp(signed, min, max);
                if (level != cur) ok &= _colorSet!(_ctx, a, d, ADL_DISPLAY_COLOR_HUE, level) == ADL_OK;
            }
        }
        return ok;
    }

    public void Dispose()
    {
        try { if (_ctx != IntPtr.Zero) _destroy?.Invoke(_ctx); } catch { }
    }
}
