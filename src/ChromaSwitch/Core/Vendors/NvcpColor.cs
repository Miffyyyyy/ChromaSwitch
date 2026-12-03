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
///
/// NVCP addresses monitors as [gpu, display]. Each Windows display is mapped to its address
/// by monitor name, cross-checked against the per-monitor vibrance NVCP exposes (setting 0x101)
/// and, when names can't tell monitors apart (two identical models), confirmed by nudging that
/// monitor's vibrance by one invisible step through NVAPI and seeing which address follows.
/// A monitor that can't be confirmed keeps the Windows curve, so nothing is ever applied to the
/// wrong screen.
/// </summary>
public sealed class NvcpColor : IDisposable
{
    const uint DesktopColorSetting = 0x106;
    const uint VibranceSetting = 0x101;
    const int BufferBytes = 48; // { 0, size, B[3], C[3], G[3], 0 }
    const int MaxGpus = 4, MaxDisplaysPerGpu = 16, AddressBytes = 128;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate int InitFn(int a0, IntPtr a1, IntPtr hModule, int a3, IntPtr state);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate int SettingFn(int kind, IntPtr address, uint id, [In, Out] uint[] buffer, uint size);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate int NameFn(IntPtr address, int a1, int chars, IntPtr buffer, int bufferChars);

    /// <summary>One monitor as NVCP sees it.</summary>
    public sealed record Output(int Gpu, int Display, string Name)
    {
        public override string ToString() => $"[{Gpu},{Display}] '{Name}'";
    }

    readonly object _gate = new();
    readonly IntPtr _lib, _state;
    readonly SettingFn? _get, _set;
    readonly InitFn? _init;
    readonly NameFn? _name;
    readonly Dictionary<string, IntPtr> _addresses = new(StringComparer.OrdinalIgnoreCase); // gdi → address
    readonly Dictionary<(int, int), IntPtr> _pool = new(); // reused native address blocks

    public bool Available { get; }
    public string Status { get; private set; } = "Not loaded";
    /// <summary>gdi → NVCP output, for diagnostics.</summary>
    public IReadOnlyDictionary<string, Output> Mapping { get; private set; } = new Dictionary<string, Output>();

    public NvcpColor()
    {
        try
        {
            var path = FindNvcpl();
            if (path == null) { Status = "NVIDIA Control Panel library not found"; return; }
            if (!NativeLibrary.TryLoad(path, out _lib)) { Status = "NVIDIA Control Panel library failed to load"; return; }

            T? Get<T>(string name) where T : Delegate =>
                NativeLibrary.TryGetExport(_lib, name, out var p) ? Marshal.GetDelegateForFunctionPointer<T>(p) : null;
            var init = _init = Get<InitFn>("NvCplApiInit");
            _get = Get<SettingFn>("NvCplApiGetSetting");
            _set = Get<SettingFn>("NvCplApiSetSetting");
            _name = Get<NameFn>("NvCplApiGetFriendlyNameW"); // optional: without it, mapping relies on the vibrance check
            if (init == null || _get == null || _set == null) { Status = "NVIDIA Control Panel API not found in this driver"; return; }

            _state = Marshal.AllocHGlobal(4096);
            Zero(_state, 4096);
            int r = init(1, IntPtr.Zero, _lib, 1, _state);
            if (r != 0) { Status = $"NVIDIA Control Panel API init failed ({r})"; return; }

            var outputs = Enumerate();
            Available = outputs.Count > 0;
            Status = Available ? $"NVIDIA Control Panel color · {outputs.Count} monitor(s)" : "NVIDIA Control Panel color setting unavailable";
            Logger.Info($"NVCP color API: {Status} ({path}): {string.Join(", ", outputs)}");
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

    // ───────────────────────── addressing ─────────────────────────

    IntPtr Address(int gpu, int display)
    {
        if (_pool.TryGetValue((gpu, display), out var a)) return a;
        a = Marshal.AllocHGlobal(AddressBytes);
        Zero(a, AddressBytes);
        Marshal.WriteInt32(a, 0, gpu);
        Marshal.WriteInt32(a, 4, display);
        return _pool[(gpu, display)] = a;
    }

    uint[]? ReadAt(IntPtr address)
    {
        var buf = new uint[12];
        buf[1] = BufferBytes;
        return _get!(1, address, DesktopColorSetting, buf, BufferBytes) == 0 && buf[1] == BufferBytes ? buf[2..11] : null;
    }

    int? VibranceAt(IntPtr address)
    {
        var buf = new uint[4];
        return _get!(1, address, VibranceSetting, buf, 4) == 0 ? (int)buf[0] : null;
    }

    string NameAt(IntPtr address)
    {
        if (_name == null) return "";
        var buf = Marshal.AllocHGlobal(512);
        try
        {
            Zero(buf, 512);
            return _name(address, 1, 0x80, buf, 0x80) == 0 ? (Marshal.PtrToStringUni(buf) ?? "").Trim() : "";
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    /// <summary>Every monitor NVCP can set desktop color on, across all NVIDIA GPUs.</summary>
    public List<Output> Enumerate()
    {
        var list = new List<Output>();
        if (_get == null) return list;
        lock (_gate)
        {
            for (int gpu = 0; gpu < MaxGpus; gpu++)
            {
                int misses = 0;
                for (int disp = 0; disp < MaxDisplaysPerGpu && misses < 4; disp++)
                {
                    var a = Address(gpu, disp);
                    if (ReadAt(a) == null) { misses++; continue; }
                    misses = 0;
                    list.Add(new Output(gpu, disp, NameAt(a)));
                }
            }
        }
        return list;
    }

    /// <summary>
    /// Works out which NVCP output drives each NVIDIA monitor. <paramref name="displays"/> are the
    /// NVIDIA-driven Windows displays (gdi name + Windows' monitor name). Displays that can't be
    /// confirmed are left out, so the engine keeps the Windows curve for them.
    /// </summary>
    public void Map(IReadOnlyList<(string Gdi, string Name)> displays, NvidiaColor nvidia)
    {
        if (!Available) return;
        try
        {
            lock (_gate)
            {
                // Ask the NVIDIA service to refresh its display inventory after hot-plug.
                if (_init != null)
                {
                    int result = _init(1, IntPtr.Zero, _lib, 1, _state);
                    if (result != 0) Logger.Warn($"NVCP inventory refresh returned {result}");
                }
                var outputs = Enumerate();
                var found = new Dictionary<string, Output>(StringComparer.OrdinalIgnoreCase);

                // 1. Unique name matches, sanity-checked against the vibrance level both APIs report.
                foreach (var (di, oi) in MatchByName(displays.Select(d => d.Name).ToList(), outputs.Select(o => o.Name).ToList()))
                {
                    var o = outputs[oi];
                    if (!VibranceAgrees(displays[di].Gdi, Address(o.Gpu, o.Display), nvidia)) continue; // names agree, hardware doesn't
                    found[displays[di].Gdi] = o;
                }

                // 2. A single monitor on a single output can't be anything else.
                if (displays.Count == 1 && outputs.Count == 1 && found.Count == 0)
                    found[displays[0].Gdi] = outputs[0];

                // 3. Everything left (identical models, missing names): nudge vibrance one step and see which output follows.
                foreach (var (gdi, _) in displays.Where(d => !found.ContainsKey(d.Gdi)))
                {
                    var free = outputs.Where(o => !found.Values.Contains(o)).ToList();
                    if (free.Count == 0) break;
                    if (Probe(gdi, free, nvidia) is { } hit) found[gdi] = hit;
                }

                _addresses.Clear();
                foreach (var (gdi, o) in found) _addresses[gdi] = Address(o.Gpu, o.Display);
                Mapping = found;
                Status = $"NVIDIA Control Panel color · {found.Count} of {displays.Count} NVIDIA monitor(s)";
                Logger.Info("NVCP mapping: " + string.Join(", ", displays.Select(d =>
                    $"{d.Gdi.Replace(@"\\.\", "")}='{d.Name}' → {(found.TryGetValue(d.Gdi, out var o) ? o.ToString() : "Windows curve")}")));
            }
        }
        catch (Exception ex)
        {
            lock (_gate) { _addresses.Clear(); Mapping = new Dictionary<string, Output>(); }
            Logger.Error("NVCP mapping failed", ex);
        }
    }

    /// <summary>
    /// NVAPI and NVCP report the same vibrance for the same monitor. NVCP's copy can lag a moment
    /// behind a fresh change, so a mismatch is re-checked for a short while before it counts.
    /// </summary>
    bool VibranceAgrees(string gdi, IntPtr address, NvidiaColor nvidia)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            var mine = nvidia.GetVibranceLevel(gdi);
            var theirs = VibranceAt(address);
            if (mine == null || theirs == null || mine == theirs) return true;
            if (sw.ElapsedMilliseconds > 500) return false;
            Thread.Sleep(40);
        }
    }

    /// <summary>Moves <paramref name="gdi"/>'s vibrance one step via NVAPI and returns the single NVCP output that moved with it.</summary>
    Output? Probe(string gdi, List<Output> candidates, NvidiaColor nvidia)
    {
        var level = nvidia.GetVibranceLevel(gdi);
        if (level == null) return null;
        int delta = level.Value > 0 ? -1 : 1;
        var before = candidates.Select(o => VibranceAt(Address(o.Gpu, o.Display))).ToList();
        if (!nvidia.SetVibranceLevel(gdi, level.Value + delta)) return null;
        try
        {
            // NVCP picks the change up a moment later; give it up to ~0.6 s.
            var sw = Stopwatch.StartNew();
            while (true)
            {
                var moved = candidates.Where((o, i) => before[i].HasValue && VibranceAt(Address(o.Gpu, o.Display)) == before[i] + delta).ToList();
                if (moved.Count > 0 || sw.ElapsedMilliseconds > 600) return moved.Count == 1 ? moved[0] : null;
                Thread.Sleep(40);
            }
        }
        finally { nvidia.SetVibranceLevel(gdi, level.Value); }
    }

    /// <summary>
    /// Pairs Windows monitor names with NVCP names. NVCP often adds the maker ("Samsung S24E450"
    /// vs Windows' "S24E450"), so a name matches when one contains the other after dropping
    /// punctuation. Only one-to-one pairs are returned; duplicates are left for the vibrance check.
    /// </summary>
    public static Dictionary<int, int> MatchByName(IReadOnlyList<string> windowsNames, IReadOnlyList<string> nvcpNames)
    {
        static string Norm(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        static bool Same(string a, string b) => a.Length >= 3 && b.Length >= 3 && (a.Contains(b) || b.Contains(a));

        var w = windowsNames.Select(Norm).ToList();
        var n = nvcpNames.Select(Norm).ToList();
        var result = new Dictionary<int, int>();
        for (int i = 0; i < w.Count; i++)
        {
            var hits = Enumerable.Range(0, n.Count).Where(j => Same(w[i], n[j])).ToList();
            if (hits.Count != 1) continue;
            int j = hits[0];
            if (Enumerable.Range(0, w.Count).Count(k => Same(w[k], n[j])) != 1) continue;
            result[i] = j;
        }
        return result;
    }

    public bool Has(string gdi) { lock (_gate) return _addresses.ContainsKey(gdi); }

    uint[]? Read(string gdi)
    {
        lock (_gate) return _addresses.TryGetValue(gdi, out var a) ? ReadAt(a) : null;
    }

    // ───────────────────────── color ─────────────────────────

    public static uint[] Encode(ColorSettings s) =>
    [
        ToStoredPercent(s.Red.Brightness), ToStoredPercent(s.Green.Brightness), ToStoredPercent(s.Blue.Brightness),
        ToStoredPercent(s.Red.Contrast), ToStoredPercent(s.Green.Contrast), ToStoredPercent(s.Blue.Contrast),
        ToStoredGamma(s.Red.Gamma), ToStoredGamma(s.Green.Gamma), ToStoredGamma(s.Blue.Gamma),
    ];

    /// <summary>Applies brightness/contrast/gamma to one monitor. Returns false if the driver refused.</summary>
    public bool Apply(string gdi, ColorSettings s)
    {
        if (!Available) return false;
        try
        {
            var values = Encode(s);
            lock (_gate)
            {
                if (!_addresses.TryGetValue(gdi, out var a)) return false;
                var current = ReadAt(a);
                if (current != null && current.SequenceEqual(values)) return true;
                var buf = new uint[12];
                buf[1] = BufferBytes;
                Array.Copy(values, 0, buf, 2, 9);
                return _set!(1, a, DesktopColorSetting, buf, BufferBytes) == 0;
            }
        }
        catch (Exception ex) { Logger.Error("NVCP color apply failed", ex); return false; }
    }

    /// <summary>True when the driver currently holds exactly these values on that monitor.</summary>
    public bool Matches(string gdi, ColorSettings s)
    {
        var current = Read(gdi);
        return current == null || current.SequenceEqual(Encode(s)); // unreadable: don't fight it
    }

    /// <summary>A monitor's current NVCP brightness/contrast/gamma as ChromaSwitch values.</summary>
    public (ChannelValues r, ChannelValues g, ChannelValues b)? Current(string gdi)
    {
        try
        {
            var v = Read(gdi);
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
