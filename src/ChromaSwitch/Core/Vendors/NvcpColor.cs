using System.Diagnostics;
using System.Runtime.InteropServices;
using ChromaSwitch.Services;

namespace ChromaSwitch.Core.Vendors;

/// <summary>
/// Brightness / contrast / gamma through the NVIDIA Control Panel's own settings API
/// (nvcpl.dll, setting 0x106 "desktop color"). The driver applies them in the GPU's color
/// pipeline exactly like NVCP's sliders: no Windows gamma ramp, nothing stacked, and NVCP
/// shows the same numbers. Values use NVCP's internal units: brightness/contrast 80–120
/// (0–100 %), gamma ×100.
/// </summary>
public sealed class NvcpColor : IDisposable
{
    const uint DesktopColorSetting = 0x106;
    const int BufferBytes = 48; // { 0, size, B[3], C[3], G[3], 0 }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate int InitFn(int a0, IntPtr a1, IntPtr hModule, int a3, IntPtr state);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate int SettingFn(int kind, IntPtr address, uint id, [In, Out] uint[] buffer, uint size);

    readonly object _gate = new();
    readonly IntPtr _lib, _address, _state;
    readonly SettingFn? _get, _set;

    public bool Available { get; }
    public string Status { get; } = "Not loaded";

    public NvcpColor()
    {
        try
        {
            var path = FindNvcpl();
            if (path == null) { Status = "NVIDIA Control Panel library not found"; return; }
            if (!NativeLibrary.TryLoad(path, out _lib)) { Status = "NVIDIA Control Panel library failed to load"; return; }

            T? Get<T>(string name) where T : Delegate =>
                NativeLibrary.TryGetExport(_lib, name, out var p) ? Marshal.GetDelegateForFunctionPointer<T>(p) : null;
            var init = Get<InitFn>("NvCplApiInit");
            _get = Get<SettingFn>("NvCplApiGetSetting");
            _set = Get<SettingFn>("NvCplApiSetSetting");
            if (init == null || _get == null || _set == null) { Status = "NVIDIA Control Panel API not found in this driver"; return; }

            _state = Marshal.AllocHGlobal(4096);
            _address = Marshal.AllocHGlobal(128);
            Zero(_state, 4096);
            Zero(_address, 128); // all-zero address = the display NVCP's desktop-color page targets
            int r = init(1, IntPtr.Zero, _lib, 1, _state);
            if (r != 0) { Status = $"NVIDIA Control Panel API init failed ({r})"; return; }

            Available = Read() != null;
            Status = Available ? "Brightness, contrast and gamma via NVIDIA Control Panel" : "NVIDIA Control Panel color setting unavailable";
            Logger.Info($"NVCP color API: {Status} ({path})");
        }
        catch (Exception ex)
        {
            Status = "NVIDIA Control Panel API error: " + ex.Message;
            Logger.Error("NVCP color API init failed", ex);
        }
    }

    /// <summary>nvcpl.dll from the driver package that's actually running.</summary>
    static string? FindNvcpl()
    {
        try
        {
            // nvapi64.dll in System32 forwards to nvapi64_impl.dll inside the active DriverStore folder.
            foreach (ProcessModule m in Process.GetCurrentProcess().Modules)
            {
                if (!m.ModuleName.Equals("nvapi64_impl.dll", StringComparison.OrdinalIgnoreCase)) continue;
                var candidate = Path.Combine(Path.GetDirectoryName(m.FileName)!, "nvcpl.dll");
                if (File.Exists(candidate)) return candidate;
            }
            var root = Path.Combine(Environment.SystemDirectory, "DriverStore", "FileRepository");
            return Directory.EnumerateDirectories(root, "nv_disp*")
                .Select(d => Path.Combine(d, "nvcpl.dll"))
                .Where(File.Exists)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }
        catch { return null; }
    }

    static void Zero(IntPtr p, int n) { for (int i = 0; i < n; i++) Marshal.WriteByte(p, i, 0); }

    public static uint ToStoredPercent(double pct) => (uint)Math.Round(100 + (Math.Clamp(pct, 0, 100) - 50) * 0.4);
    public static uint ToStoredGamma(double g) => (uint)Math.Round(Math.Clamp(g, ChannelValues.MinGamma, ChannelValues.MaxGamma) * 100);
    public static double FromStoredPercent(uint v) => Math.Clamp(Math.Round(50 + ((int)v - 100) * 2.5), 0, 100);
    public static double FromStoredGamma(uint v) => Math.Clamp(v / 100.0, ChannelValues.MinGamma, ChannelValues.MaxGamma);

    /// <summary>Raw stored values: [B r,g,b, C r,g,b, G r,g,b].</summary>
    uint[]? Read()
    {
        lock (_gate)
        {
            var buf = new uint[12];
            buf[1] = BufferBytes;
            return _get!(1, _address, DesktopColorSetting, buf, BufferBytes) == 0 && buf[1] == BufferBytes ? buf[2..11] : null;
        }
    }

    public static uint[] Encode(ColorSettings s) =>
    [
        ToStoredPercent(s.Red.Brightness), ToStoredPercent(s.Green.Brightness), ToStoredPercent(s.Blue.Brightness),
        ToStoredPercent(s.Red.Contrast), ToStoredPercent(s.Green.Contrast), ToStoredPercent(s.Blue.Contrast),
        ToStoredGamma(s.Red.Gamma), ToStoredGamma(s.Green.Gamma), ToStoredGamma(s.Blue.Gamma),
    ];

    /// <summary>Applies brightness/contrast/gamma. Returns false if the driver refused.</summary>
    public bool Apply(ColorSettings s)
    {
        if (!Available) return false;
        try
        {
            var values = Encode(s);
            lock (_gate)
            {
                var current = Read();
                if (current != null && current.SequenceEqual(values)) return true;
                var buf = new uint[12];
                buf[1] = BufferBytes;
                Array.Copy(values, 0, buf, 2, 9);
                return _set!(1, _address, DesktopColorSetting, buf, BufferBytes) == 0;
            }
        }
        catch (Exception ex) { Logger.Error("NVCP color apply failed", ex); return false; }
    }

    /// <summary>True when the driver currently holds exactly these values.</summary>
    public bool Matches(ColorSettings s)
    {
        var current = Read();
        return current == null || current.SequenceEqual(Encode(s)); // unreadable: don't fight it
    }

    /// <summary>Current NVCP brightness/contrast/gamma as ChromaSwitch values.</summary>
    public (ChannelValues r, ChannelValues g, ChannelValues b)? Current()
    {
        try
        {
            var v = Read();
            if (v == null) return null;
            ChannelValues Ch(int i) => new() { Brightness = FromStoredPercent(v[i]), Contrast = FromStoredPercent(v[3 + i]), Gamma = FromStoredGamma(v[6 + i]) };
            return (Ch(0), Ch(1), Ch(2));
        }
        catch { return null; }
    }

    public void Dispose()
    {
        // The library keeps its own connection to the NVIDIA service for the life of the process.
    }
}
