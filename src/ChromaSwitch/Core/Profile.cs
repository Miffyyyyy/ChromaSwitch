using System.Text.Json.Serialization;

namespace ChromaSwitch.Core;

public enum ActivationMode { Focused, Running }
/// <summary>For a game profile: which of ChromaSwitch's monitors it colors. For the Default profile: which monitors ChromaSwitch controls at all.</summary>
public enum MonitorTarget { All, GameMonitor, Selected, Main }
public enum RuleKind { ExeName, Folder }
public enum ExitBehavior { KeepDefault, ResetNeutral }

public sealed class MatchRule
{
    public RuleKind Kind { get; set; }
    public string Value { get; set; } = "";

    public MatchRule() { }
    public MatchRule(RuleKind kind, string value) { Kind = kind; Value = value; }

    [JsonIgnore]
    public string Display => Kind == RuleKind.ExeName ? Value : $"{Value}\\*";

    public static string NormalizeExe(string exe)
    {
        exe = exe.Trim().Trim('"');
        exe = Path.GetFileName(exe);
        if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) exe += ".exe";
        return exe;
    }

    public static string NormalizeFolder(string folder)
    {
        folder = folder.Trim().Trim('"');
        try { folder = Path.GetFullPath(folder); } catch { /* keep as typed */ }
        return folder.TrimEnd('\\', '/');
    }
}

/// <summary>A global hotkey (Win32 modifier flags + virtual key).</summary>
/// <summary>
/// A global shortcut of 1–4 keys (virtual-key codes, left/right modifiers merged).
/// "Modifiers + one key" combos use Windows' RegisterHotKey; anything else (a lone F-key,
/// two normal keys together, …) is detected by a pass-through keyboard listener.
/// </summary>
public sealed class Hotkey
{
    public const int MaxKeys = 4;
    public const uint VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_LWIN = 0x5B;

    List<uint> _keys = [];
    uint _legacyMods, _legacyKey;

    public Hotkey() { }
    public Hotkey(uint modifiers, uint key) { _keys = FromClassic(modifiers, key); }
    public Hotkey(IEnumerable<uint> keys) { _keys = Normalize(keys); }

    /// <summary>The keys, modifiers first (Ctrl, Alt, Shift, Win), then the rest in press order.</summary>
    public List<uint> Keys
    {
        get
        {
            if (_keys.Count == 0 && _legacyKey != 0) { _keys = FromClassic(_legacyMods, _legacyKey); _legacyKey = 0; }
            return _keys;
        }
        set => _keys = Normalize(value ?? []);
    }

    // Read-only compatibility with settings saved by earlier builds ({"Modifiers":7,"Key":82}).
    [JsonPropertyName("Modifiers"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public uint LegacyModifiers { get => 0; set => _legacyMods = value; }
    [JsonPropertyName("Key"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public uint LegacyKey { get => 0; set => _legacyKey = value; }

    public static bool IsModifier(uint vk) => vk is VK_SHIFT or VK_CONTROL or VK_MENU or VK_LWIN;

    /// <summary>Maps left/right variants to one code so either side works.</summary>
    public static uint NormalizeKey(uint vk) => vk switch
    {
        0xA0 or 0xA1 => VK_SHIFT,
        0xA2 or 0xA3 => VK_CONTROL,
        0xA4 or 0xA5 => VK_MENU,
        0x5C => VK_LWIN,
        _ => vk,
    };

    /// <summary>Keys that are safe to use alone because nobody types with them.</summary>
    public static bool IsSafeAlone(uint vk) =>
        vk is >= 0x70 and <= 0x87      // F1–F24
        || vk is >= 0x60 and <= 0x6F   // numpad
        || vk is 0x2D or 0x24 or 0x23 or 0x21 or 0x22 // Insert, Home, End, PageUp, PageDown
        || vk is 0x13 or 0x91 or 0x2C  // Pause, ScrollLock, PrintScreen
        || vk is >= 0xA6 and <= 0xB7;  // browser / media keys

    static readonly uint[] ModOrder = [VK_CONTROL, VK_MENU, VK_SHIFT, VK_LWIN];

    static List<uint> Normalize(IEnumerable<uint> keys)
    {
        var distinct = keys.Select(NormalizeKey).Where(k => k != 0).Distinct().ToList();
        var mods = ModOrder.Where(distinct.Contains);
        var rest = distinct.Where(k => !IsModifier(k));
        return mods.Concat(rest).Take(MaxKeys).ToList();
    }

    static List<uint> FromClassic(uint mods, uint key)
    {
        var list = new List<uint>();
        if ((mods & Interop.Native.MOD_CONTROL) != 0) list.Add(VK_CONTROL);
        if ((mods & Interop.Native.MOD_ALT) != 0) list.Add(VK_MENU);
        if ((mods & Interop.Native.MOD_SHIFT) != 0) list.Add(VK_SHIFT);
        if ((mods & Interop.Native.MOD_WIN) != 0) list.Add(VK_LWIN);
        if (key != 0) list.Add(key);
        return Normalize(list);
    }

    [JsonIgnore] public IEnumerable<uint> NonModifiers => Keys.Where(k => !IsModifier(k));

    /// <summary>Why this combination can't be used, or null when it's fine.</summary>
    [JsonIgnore]
    public string? Problem
    {
        get
        {
            var keys = Keys;
            var normal = NonModifiers.ToList();
            if (keys.Count == 0) return "Press some keys";
            if (keys.Count > MaxKeys) return $"Use at most {MaxKeys} keys";
            if (normal.Count == 0) return "Add a non-modifier key";
            bool hasRealModifier = keys.Any(k => k is VK_CONTROL or VK_MENU or VK_LWIN);
            if (!hasRealModifier && normal.Count == 1 && !IsSafeAlone(normal[0]))
                return keys.Contains(VK_SHIFT) ? "Shift + a letter would fire while typing" : "That key alone would fire while typing";
            return null;
        }
    }

    [JsonIgnore] public bool IsValid => Problem == null;

    /// <summary>True for "modifiers + exactly one key", which Windows can register natively.</summary>
    [JsonIgnore] public bool IsClassic => NonModifiers.Count() == 1 && Keys.Any(IsModifier);

    [JsonIgnore]
    public uint ModifierFlags
    {
        get
        {
            uint m = 0;
            foreach (var k in Keys)
                m |= k switch
                {
                    VK_CONTROL => Interop.Native.MOD_CONTROL, VK_MENU => Interop.Native.MOD_ALT,
                    VK_SHIFT => Interop.Native.MOD_SHIFT, VK_LWIN => Interop.Native.MOD_WIN, _ => 0u,
                };
            return m;
        }
    }

    public bool SameAs(Hotkey? o) => o != null && o.Keys.Count == Keys.Count && !o.Keys.Except(Keys).Any();

    public Hotkey Clone() => new(Keys);

    public override string ToString() => string.Join(" + ", Keys.Select(KeyName));

    public static string KeyName(uint vk)
    {
        switch (vk)
        {
            case VK_CONTROL: return "Ctrl";
            case VK_MENU: return "Alt";
            case VK_SHIFT: return "Shift";
            case VK_LWIN: return "Win";
        }
        return VkName(vk);
    }

    static string VkName(uint vk)
    {
        try
        {
            var key = System.Windows.Input.KeyInterop.KeyFromVirtualKey((int)vk);
            var s = key.ToString();
            if (s.Length == 2 && s[0] == 'D' && char.IsDigit(s[1])) return s[1..];
            if (s.StartsWith("NumPad")) return "Num " + s[6..];
            return s switch
            {
                "Oem3" => "`", "OemMinus" => "-", "OemPlus" => "=", "OemOpenBrackets" => "[", "Oem6" => "]",
                "Oem5" => "\\", "Oem1" => ";", "OemQuotes" => "'", "OemComma" => ",", "OemPeriod" => ".",
                "OemQuestion" => "/", "Next" => "PageDown", "Prior" => "PageUp", "Return" => "Enter", "Capital" => "CapsLock",
                _ => s,
            };
        }
        catch { return $"0x{vk:X2}"; }
    }
}

public sealed class Profile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "New profile";
    public bool IsDefault { get; set; }
    public bool Enabled { get; set; } = true;
    public List<MatchRule> Rules { get; set; } = [];
    public ActivationMode Activation { get; set; } = ActivationMode.Focused;
    public MonitorTarget Target { get; set; } = MonitorTarget.GameMonitor; // game/apps follow their window; Default is set to Main
    public List<string> MonitorIds { get; set; } = [];
    public ColorSettings Color { get; set; } = new();
    public Dictionary<string, ColorSettings> MonitorColors { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, bool> DesktopManagement { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public ColorSettings ColorFor(string id) => MonitorColors.GetValueOrDefault(id) ?? Color;
    public Hotkey? Hotkey { get; set; }
    /// <summary>Executable used for the profile's icon.</summary>
    public string? IconPath { get; set; }
    /// <summary>Where the game was found (Steam, Epic, …) — informational.</summary>
    public string? Source { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    public Profile Clone(bool newId)
    {
        var p = new Profile
        {
            Id = newId ? Guid.NewGuid() : Id,
            Name = Name, IsDefault = IsDefault, Enabled = Enabled,
            Rules = Rules.Select(r => new MatchRule(r.Kind, r.Value)).ToList(),
            Activation = Activation, Target = Target, MonitorIds = [.. MonitorIds],
            DesktopManagement = new(DesktopManagement, StringComparer.OrdinalIgnoreCase),
            MonitorColors = MonitorColors.ToDictionary(x => x.Key, x => x.Value.Clone(), StringComparer.OrdinalIgnoreCase),
            Color = Color.Clone(), Hotkey = Hotkey?.Clone(),
            IconPath = IconPath, Source = Source, CreatedUtc = newId ? DateTime.UtcNow : CreatedUtc,
        };
        return p;
    }

    public void Sanitize()
    {
        Name = string.IsNullOrWhiteSpace(Name) ? (IsDefault ? "Default" : "Untitled") : Name.Trim();
        if (Name.Length > 64) Name = Name[..64];
        Rules ??= [];
        Rules.RemoveAll(r => r == null || string.IsNullOrWhiteSpace(r.Value));
        MonitorIds ??= [];
        Color ??= new();
        Color.Sanitize();
        DesktopManagement = new(DesktopManagement ?? new(), StringComparer.OrdinalIgnoreCase);
        MonitorColors ??= new();
        var colors = new Dictionary<string, ColorSettings>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, look) in MonitorColors)
        {
            if (string.IsNullOrWhiteSpace(id) || look == null) continue;
            look.Sanitize();
            colors[id] = look;
        }
        MonitorColors = colors;
        if (Hotkey is { IsValid: false }) Hotkey = null;
        if (!Enum.IsDefined(Activation)) Activation = ActivationMode.Focused;
        if (!Enum.IsDefined(Target)) Target = MonitorTarget.All;
    }
}

public sealed class AppSettings
{
    public const int CurrentSchema = 5;
    public int SchemaVersion { get; set; } = CurrentSchema;
    public List<Profile> Profiles { get; set; } = [];

    public bool LightTheme { get; set; }
    public bool AutoSwitch { get; set; } = true;
    public bool StartWithWindows { get; set; }
    public bool StartMinimized { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    public bool ShowOsd { get; set; } = true;
    public int TransitionMs { get; set; } = 300;
    public bool Enforce { get; set; } = true;
    public bool LivePreview { get; set; } = true;
    public bool SoftwareSaturation { get; set; }
    public ExitBehavior OnExit { get; set; } = ExitBehavior.KeepDefault;

    // Short, easy defaults: a row of Ctrl+F-keys, plus Alt+P to capture a reference shot.
    public static Hotkey DefaultPanic => new(Interop.Native.MOD_CONTROL, 0x78);   // Ctrl+F9
    public static Hotkey DefaultFilter => new(Interop.Native.MOD_CONTROL, 0x79);  // Ctrl+F10
    public static Hotkey DefaultCycle => new(Interop.Native.MOD_CONTROL, 0x7A);   // Ctrl+F11
    public static Hotkey DefaultCapture => new(Interop.Native.MOD_ALT, 0x50);     // Alt+P

    public Hotkey? ToggleAutoHotkey { get; set; } = DefaultFilter; // game filter on/off
    public Hotkey? CycleHotkey { get; set; } = DefaultCycle;
    public Hotkey? PanicHotkey { get; set; } = DefaultPanic;
    public Hotkey? CaptureHotkey { get; set; } = DefaultCapture;

    public bool FirstRunCompleted { get; set; }
    public bool TrayHintShown { get; set; }
    public double WindowWidth { get; set; }
    public double WindowHeight { get; set; }

    [JsonIgnore] public Profile Default => Profiles.First(p => p.IsDefault);

    public void Sanitize()
    {
        Profiles ??= [];
        Profiles.RemoveAll(p => p == null);
        foreach (var p in Profiles) p.Sanitize();

        // Exactly one Default profile, always first.
        var defaults = Profiles.Where(p => p.IsDefault).ToList();
        if (defaults.Count == 0)
        {
            Profiles.Insert(0, new Profile { Name = "Default", IsDefault = true, Target = MonitorTarget.Main });
        }
        else
        {
            foreach (var extra in defaults.Skip(1)) extra.IsDefault = false;
            Profiles.Remove(defaults[0]);
            Profiles.Insert(0, defaults[0]);
        }
        var def = Profiles[0];
        def.Rules.Clear();
        if (def.Target == MonitorTarget.GameMonitor) def.Target = MonitorTarget.Main;
        def.Enabled = true;

        // Duplicate ids (hand-edited files / imports).
        var seen = new HashSet<Guid>();
        foreach (var p in Profiles) if (!seen.Add(p.Id)) { p.Id = Guid.NewGuid(); seen.Add(p.Id); }

        TransitionMs = Math.Clamp(TransitionMs, 0, 2000);
        if (!Enum.IsDefined(OnExit)) OnExit = ExitBehavior.KeepDefault;
        if (ToggleAutoHotkey is { IsValid: false }) ToggleAutoHotkey = null;
        if (CycleHotkey is { IsValid: false }) CycleHotkey = null;
        if (PanicHotkey is { IsValid: false }) PanicHotkey = null;
        if (CaptureHotkey is { IsValid: false }) CaptureHotkey = null;

        // v1 -> v2: replace the old 4-key default shortcuts with the short ones (custom ones are kept).
        if (SchemaVersion < 2)
        {
            const uint cas = Interop.Native.MOD_CONTROL | Interop.Native.MOD_ALT | Interop.Native.MOD_SHIFT;
            if (PanicHotkey == null || PanicHotkey.SameAs(new Hotkey(cas, 0x52))) PanicHotkey = DefaultPanic;
            if (ToggleAutoHotkey == null || ToggleAutoHotkey.SameAs(new Hotkey(cas, 0x53)) || ToggleAutoHotkey.SameAs(new Hotkey(cas, 0x46))) ToggleAutoHotkey = DefaultFilter;
            if (CycleHotkey == null || CycleHotkey.SameAs(new Hotkey(cas, 0x43))) CycleHotkey = DefaultCycle;
            CaptureHotkey ??= DefaultCapture;
            SchemaVersion = 2;
        }

        // v2 -> v3: ChromaSwitch controls only the main monitor unless told otherwise; other monitors are the user's.
        if (SchemaVersion < 3)
        {
            def.Target = MonitorTarget.Main;
            SchemaVersion = 3;
        }

        // v3 -> v5: every profile picks its own monitors; game/apps on the old "All" default (or the short-lived
        // "Main" default of unreleased v4 builds) follow their window instead.
        if (SchemaVersion < 5)
        {
            var old = SchemaVersion < 4 ? MonitorTarget.All : MonitorTarget.Main;
            foreach (var p in Profiles.Where(p => !p.IsDefault && p.Target == old)) p.Target = MonitorTarget.GameMonitor;
            SchemaVersion = 5;
        }
    }
}
