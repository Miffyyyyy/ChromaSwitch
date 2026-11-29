using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ChromaSwitch.Core;
using ChromaSwitch.Interop;
using Microsoft.Win32;

namespace ChromaSwitch.Services;

/// <summary>Extracts and caches exe icons as frozen WPF images.</summary>
public static class IconCache
{
    static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static ImageSource? Get(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        return Cache.GetOrAdd(path, p =>
        {
            try
            {
                if (!File.Exists(p)) return null;
                using var icon = System.Drawing.Icon.ExtractIcon(p, 0, 64) ?? System.Drawing.Icon.ExtractAssociatedIcon(p);
                if (icon == null) return null;
                var src = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            catch { return null; }
        });
    }
}

/// <summary>"Start with Windows" through the per-user Run key (no admin, survives updates of the exe path).</summary>
public static class StartupManager
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "ChromaSwitch";

    public static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "ChromaSwitch.exe");

    public static bool IsEnabled()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue(ValueName) is string s && s.Contains(ExePath, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public static bool HasEntry()
    {
        try { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue(ValueName) != null; }
        catch { return false; }
    }

    public static void Set(bool enabled)
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled) k.SetValue(ValueName, $"\"{ExePath}\" --tray");
            else k.DeleteValue(ValueName, false);
        }
        catch (Exception ex) { Logger.Error("Updating startup entry failed", ex); }
    }
}

/// <summary>
/// Global hotkeys. "Modifiers + one key" use RegisterHotKey on a message-only window (works even
/// over elevated games); any other combination goes to the pass-through <see cref="KeyboardListener"/>.
/// </summary>
public sealed class HotkeyService : IDisposable
{
    readonly HwndSource _source;
    readonly Dictionary<int, Action> _actions = [];
    readonly KeyboardListener _listener = new();
    readonly List<(Hotkey, Action)> _listenerBindings = [];
    int _nextId = 1;

    public HotkeyService()
    {
        var p = new HwndSourceParameters("ChromaSwitchHotkeys") { ParentWindow = new IntPtr(-3), WindowStyle = 0 }; // HWND_MESSAGE
        _source = new HwndSource(p);
        _source.AddHook(WndProc);
    }

    /// <summary>Registers a hotkey. Returns false if another app already owns it.</summary>
    public bool Register(Hotkey? hk, Action action)
    {
        if (hk is not { IsValid: true }) return true;
        if (!hk.IsClassic)
        {
            _listenerBindings.Add((hk.Clone(), action));
            return true;
        }
        int id = _nextId++;
        if (!Native.RegisterHotKey(_source.Handle, id, hk.ModifierFlags | Native.MOD_NOREPEAT, hk.NonModifiers.First()))
        {
            Logger.Warn($"Hotkey {hk} is already in use by another application");
            return false;
        }
        _actions[id] = action;
        return true;
    }

    /// <summary>Call after a batch of <see cref="Register"/> calls to start/stop the listener as needed.</summary>
    public void Commit() => _listener.Set(_listenerBindings.ToList());

    /// <summary>Temporarily ignores every shortcut (while the user records a new one).</summary>
    public bool Suspended
    {
        get => _listener.Paused;
        set => _listener.Paused = value;
    }

    public void UnregisterAll()
    {
        foreach (var id in _actions.Keys) Native.UnregisterHotKey(_source.Handle, id);
        _actions.Clear();
        _listenerBindings.Clear();
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_HOTKEY && _actions.TryGetValue(wParam.ToInt32(), out var a))
        {
            handled = true;
            try { a(); } catch (Exception ex) { Logger.Error("Hotkey action failed", ex); }
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        UnregisterAll();
        _listener.Dispose();
        _source.Dispose();
    }
}

/// <summary>Compact share codes for profiles ("CS1:" + base64url(deflate(json))).</summary>
public static class ShareCodes
{
    const string Prefix = "CS1:";

    sealed class Payload
    {
        public string Name { get; set; } = "";
        public ColorSettings Color { get; set; } = new();
        public List<MatchRule>? Rules { get; set; }
        public ActivationMode Activation { get; set; }
    }

    public static string Encode(Profile p)
    {
        var payload = new Payload
        {
            Name = p.Name,
            Color = p.Color,
            Activation = p.Activation,
            // Folder rules are machine-specific; only share exe names.
            Rules = p.Rules.Where(r => r.Kind == RuleKind.ExeName).ToList(),
        };
        var json = JsonSerializer.SerializeToUtf8Bytes(payload, SettingsStore.Json);
        using var ms = new MemoryStream();
        using (var z = new DeflateStream(ms, CompressionLevel.SmallestSize)) z.Write(json);
        return Prefix + Convert.ToBase64String(ms.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static Profile? Decode(string? code)
    {
        try
        {
            code = code?.Trim();
            if (string.IsNullOrEmpty(code) || !code.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return null;
            var b64 = code[Prefix.Length..].Replace('-', '+').Replace('_', '/');
            b64 = b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '=');
            using var input = new MemoryStream(Convert.FromBase64String(b64));
            using var z = new DeflateStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var buffer = new byte[4096];
            int read, total = 0;
            while ((read = z.Read(buffer, 0, buffer.Length)) > 0)
            {
                total += read;
                if (total > 64 * 1024) return null; // refuse decompression bombs
                output.Write(buffer, 0, read);
            }
            var payload = JsonSerializer.Deserialize<Payload>(output.ToArray(), SettingsStore.Json);
            if (payload == null) return null;
            var profile = new Profile
            {
                Name = payload.Name,
                Color = payload.Color ?? new(),
                Activation = payload.Activation,
                Rules = payload.Rules?.Where(r => r.Kind == RuleKind.ExeName).Select(r => new MatchRule(RuleKind.ExeName, MatchRule.NormalizeExe(r.Value))).ToList() ?? [],
            };
            profile.Sanitize();
            return profile;
        }
        catch { return null; }
    }
}

/// <summary>Opens URLs / folders through the shell.</summary>
public static class Shell
{
    public static void Open(string target)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception ex) { Logger.Error($"Could not open {target}", ex); }
    }

    public static void Reveal(string path)
    {
        try { System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\""); }
        catch (Exception ex) { Logger.Error($"Could not reveal {path}", ex); }
    }
}

/// <summary>Single-instance guard: a second launch signals the first to show its window.</summary>
public sealed class SingleInstance : IDisposable
{
    public const string MutexName = "ChromaSwitch.SingleInstance";
    const string EventName = "ChromaSwitch.Activate";

    readonly Mutex _mutex;
    readonly EventWaitHandle? _event;
    readonly RegisteredWaitHandle? _wait;
    public bool IsFirst { get; }

    public SingleInstance(Action onActivate)
    {
        _mutex = new Mutex(true, MutexName, out bool created);
        IsFirst = created;
        if (created)
        {
            _event = new EventWaitHandle(false, EventResetMode.AutoReset, EventName);
            _wait = ThreadPool.RegisterWaitForSingleObject(_event, (_, _) => onActivate(), null, Timeout.Infinite, false);
        }
        else
        {
            try { using var e = EventWaitHandle.OpenExisting(EventName); e.Set(); } catch { }
        }
    }

    public void Dispose()
    {
        _wait?.Unregister(null);
        _event?.Dispose();
        if (IsFirst) { try { _mutex.ReleaseMutex(); } catch { } }
        _mutex.Dispose();
    }
}

public static class Diagnostics
{
    public static string Build(ColorEngine engine, SettingsStore store)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"ChromaSwitch {AppInfo.Version} by {AppInfo.Author} ({AppInfo.Handle})  ({(store.IsPortable ? "portable" : "installed")})");
        sb.AppendLine($"OS: {Environment.OSVersion.VersionString}  ({System.Runtime.InteropServices.RuntimeInformation.OSArchitecture})");
        sb.AppendLine($"Runtime: {Environment.Version}");
        sb.AppendLine($"Gamma range unlocked: {GammaController.IsRangeUnlocked()}");
        sb.AppendLine($"NVIDIA: {engine.Nvidia.Status}");
        sb.AppendLine($"NVCP color API: {(engine.Nvcp != null ? engine.Nvcp.Status : "not used")}");
        sb.AppendLine($"AMD: {engine.Amd.Status}");
        sb.AppendLine($"Software saturation: enabled={engine.SoftwareSaturationEnabled} active={engine.SoftwareSaturationActive}");
        sb.AppendLine("GPUs:");
        foreach (var g in DisplayManager.EnumerateGpus()) sb.AppendLine($"  {g.Name} [{g.Vendor}]");
        sb.AppendLine("Displays:");
        foreach (var s in engine.States)
            sb.AppendLine($"  {s.Display.ShortGdiName} '{s.Display.Label}' on {s.Display.AdapterName}: hdr={s.Display.IsHdr} gamma={s.Gamma} ({s.GammaStrength:P0}) vibrance={(s.NativeVibrance ? s.Vendor?.VendorName : "none")} hue={s.NativeHue} current=[{s.Current.Describe()}]");
        sb.AppendLine($"Profiles: {store.Settings.Profiles.Count}");
        foreach (var p in store.Settings.Profiles)
            sb.AppendLine($"  {(p.IsDefault ? "*" : "-")} {p.Name}: {p.Activation}/{p.Target} rules=[{string.Join(", ", p.Rules.Select(r => r.Display))}] {p.Color.Describe()}");
        sb.AppendLine("Recent log:");
        foreach (var l in Logger.RecentLines().TakeLast(60)) sb.AppendLine("  " + l);
        return sb.ToString();
    }
}

public static class AppInfo
{
    public const string Name = "ChromaSwitch";
    public const string Author = "Aizy";
    public const string Handle = "aizy_lazy";
    /// <summary>Set to "owner/repo" to show GitHub links in the app. Empty = no links.</summary>
    public const string GitHubRepo = "Miffyyyyy/ChromaSwitch";
    public const string GitHubProfile = "https://github.com/Miffyyyyy";
    public static string RepoUrl => $"https://github.com/{GitHubRepo}";
    public static string IssuesUrl => $"{RepoUrl}/issues/new";
    public static string Version
    {
        get
        {
            var v = typeof(AppInfo).Assembly.GetName().Version;
            return v == null ? "1.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
        }
    }
}
