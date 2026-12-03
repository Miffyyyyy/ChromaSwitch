using System.Text;
using System.Windows.Forms;
using System.Windows.Threading;
using ChromaSwitch.Core;
using ChromaSwitch.Detection;
using ChromaSwitch.Interop;
using Microsoft.Win32;

namespace ChromaSwitch.Services;

public enum SwitchMode { Auto, Manual, Preview, Paused, Reset }

/// <summary>
/// The brain: watches the foreground app and running processes, decides which profile should be
/// on which monitor, and drives the color engine, tray, hotkeys and on-screen notifications.
/// </summary>
public sealed class AppController : IDisposable
{
    static readonly HashSet<string> TransientShellClasses = new(StringComparer.Ordinal)
    {
        "MultitaskingViewFrame", "TaskSwitcherWnd", "TaskSwitcherOverlayWnd", "ForegroundStaging", "XamlExplorerHostIslandWindow",
        "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland",
    };

    readonly Dispatcher _dispatcher;
    readonly DispatcherTimer _fgDebounce;
    readonly DispatcherTimer _displayDebounce;
    readonly ForegroundWatcher _foreground;
    readonly ProcessWatcher _processes;
    readonly HotkeyService _hotkeys;
    TrayService? _tray;

    IntPtr _fgHwnd;
    ProcessIdentity? _fgProcess;
    string? _fgGdi;
    readonly Dictionary<Guid, string> _lastGdiForProfile = [];
    readonly EditorColors _editorColors = new();
    string? _previewDisplayId;
    string? _manualGdi;

    bool _editorChanged;
    public void SetEditor(Profile? profile) => _editorChanged |= _editorColors.Select(profile);
    bool _disposed;

    public SettingsStore Store { get; }
    public ColorEngine Engine { get; }
    public AppSettings Settings => Store.Settings;

    public Guid? ManualOverride { get; private set; }
    public bool PanicActive { get; private set; }
    public Profile? PreviewProfile { get; private set; }
    /// <summary>What is on screen right now (includes an editor preview).</summary>
    public Profile ActiveProfile { get; private set; }
    /// <summary>What auto-switching / a manual override has applied, ignoring any editor preview.</summary>
    public Profile AppliedProfile { get; private set; } = null!;
    public SwitchMode AppliedMode { get; private set; }
    public SwitchMode Mode { get; private set; }
    public List<string> HotkeyConflicts { get; } = [];
    public List<RunningApp> RecentUnmatched { get; } = [];

    /// <summary>Raised after every evaluation that changes the active profile or mode.</summary>
    public event Action? StatusChanged;
    /// <summary>Raised to show an OSD (text, sub text, gdi name of target monitor).</summary>
    public event Action<string, string, string?>? OsdRequested;
    /// <summary>Raised with an in-app notification message.</summary>
    public event Action<string>? Toast;
    /// <summary>Raised when the main window should be shown.</summary>
    public event Action? ShowWindowRequested;
    /// <summary>Raised when the app should exit.</summary>
    public event Action? ExitRequested;

    public AppController(Dispatcher dispatcher, SettingsStore store)
    {
        _dispatcher = dispatcher;
        Store = store;
        Engine = new ColorEngine(dispatcher, IsControlled)
        {
            TransitionMs = Settings.TransitionMs,
            Enforce = Settings.Enforce,
            SoftwareSaturationEnabled = Settings.SoftwareSaturation,
        };
        Engine.Notice += msg => Toast?.Invoke(msg);
        ActiveProfile = Settings.Default;
        AppliedProfile = Settings.Default;

        if (store.WasFirstRun) AdoptCurrentLookAsDefault();

        _fgDebounce = new DispatcherTimer(DispatcherPriority.Normal, dispatcher) { Interval = TimeSpan.FromMilliseconds(120) };
        _foreground = new ForegroundWatcher(dispatcher);
        _foreground.ForegroundChanged += _ => { _fgDebounce.Stop(); _fgDebounce.Start(); };
        _fgDebounce.Tick += (_, _) => { _fgDebounce.Stop(); OnForegroundChanged(_foreground.Current); };
        _foreground.MonitorChanged += OnWindowMovedMonitor;

        _processes = new ProcessWatcher(dispatcher);
        _processes.Changed += () => Evaluate(animate: true);

        _displayDebounce = new DispatcherTimer(DispatcherPriority.Normal, dispatcher) { Interval = TimeSpan.FromMilliseconds(1200) };
        _displayDebounce.Tick += (_, _) => { _displayDebounce.Stop(); OnDisplaysChanged(); };
        SystemEvents.DisplaySettingsChanged += OnSystemDisplayChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;

        _hotkeys = new HotkeyService();
        RegisterHotkeys();
        UpdateProcessWatcher();
        OnForegroundChanged(Native.GetForegroundWindow(), evaluate: false);
        Evaluate(animate: false, force: true);
    }

    public void AttachTray(System.Drawing.Icon icon)
    {
        _tray = new TrayService(icon, BuildTrayMenu);
        _tray.OpenRequested += () => ShowWindowRequested?.Invoke();
        UpdateTray();
    }

    public void ShowTrayBalloon(string title, string text) => _tray?.ShowBalloon(title, text);

    /// <summary>On first launch, keep whatever look the user already had (vibrance, hue, gamma).</summary>
    void AdoptCurrentLookAsDefault()
    {
        var primary = Engine.States.FirstOrDefault(s => s.Display.IsPrimary) ?? Engine.States.FirstOrDefault();
        if (primary == null) return;
        var captured = primary.Current.Clone();
        if (!captured.IsNeutral && Settings.Default.Color.IsNeutral)
        {
            Settings.Default.Color = captured;
            Logger.Info($"First run: adopted current look as Default ({captured.Describe()})");
        }
    }

    // ───────────────────────── evaluation ─────────────────────────

    void OnForegroundChanged(IntPtr hwnd, bool evaluate = true)
    {
        if (hwnd == IntPtr.Zero)
        {
            _fgHwnd = IntPtr.Zero; _fgProcess = null; _fgGdi = null;
            if (evaluate) Evaluate(animate: true);
            return;
        }
        var cls = new StringBuilder(128);
        Native.GetClassName(hwnd, cls, cls.Capacity);
        if (TransientShellClasses.Contains(cls.ToString())) return; // Alt-Tab, Start, overflow… keep current state

        var proc = ProcessInfo.FromWindow(hwnd);
        _fgHwnd = hwnd;
        _fgProcess = proc;
        _fgGdi = DisplayManager.GdiNameForWindow(hwnd);

        if (proc != null && proc.Pid != Environment.ProcessId && FindMatch(proc, focusedOnly: false) == null && RunningApps.IsFullscreen(hwnd))
        {
            RecentUnmatched.RemoveAll(a => string.Equals(a.ExeName, proc.ExeName, StringComparison.OrdinalIgnoreCase));
            RecentUnmatched.Insert(0, new RunningApp(RunningApps.WindowTitle(hwnd), proc.ExeName, proc.Path, proc.Pid, true));
            if (RecentUnmatched.Count > 8) RecentUnmatched.RemoveAt(RecentUnmatched.Count - 1);
        }
        if (evaluate) Evaluate(animate: true);
    }

    /// <summary>The focused game/app moved to another monitor: "Its monitor" profiles follow it.</summary>
    void OnWindowMovedMonitor(IntPtr hwnd)
    {
        if (hwnd != _fgHwnd) return; // a foreground change is pending; that path re-reads the monitor
        var gdi = DisplayManager.GdiNameForWindow(hwnd);
        if (gdi == null || string.Equals(gdi, _fgGdi, StringComparison.OrdinalIgnoreCase)) return;
        Logger.Info($"{_fgProcess?.ExeName ?? "Window"} moved to {gdi.TrimStart('\\', '.')}");
        _fgGdi = gdi;
        Evaluate(animate: true);
    }

    Profile? FindMatch(ProcessIdentity proc, bool focusedOnly)
    {
        foreach (var p in Settings.Profiles)
        {
            if (p.IsDefault || !p.Enabled || p.Rules.Count == 0) continue;
            if (focusedOnly && p.Activation != ActivationMode.Focused) continue;
            if (RuleMatcher.Matches(p, proc)) return p;
        }
        return null;
    }

    /// <summary>Recomputes which look belongs on each monitor and applies it.</summary>
    public void Evaluate(bool animate, bool force = false)
    {
        if (_disposed) return;
        var def = Settings.Default;
        Profile? active = null;
        string? activeGdi = null;
        SwitchMode mode;

        // 1) What should be applied ignoring any editor preview (manual > auto > paused).
        if (PanicActive)
        {
            mode = SwitchMode.Reset;
        }
        else if (ManualOverride is Guid id && Settings.Profiles.FirstOrDefault(p => p.Id == id) is { } manual)
        {
            active = manual;
            activeGdi = ResolveRunningMonitor(manual) ?? _manualGdi;
            mode = SwitchMode.Manual;
        }
        else if (Settings.AutoSwitch)
        {
            mode = SwitchMode.Auto;
            active = SwitchingPolicy.Automatic(Settings.Profiles, _fgProcess, _processes.Running);
            if (active != null)
            {
                activeGdi = _fgProcess != null && RuleMatcher.Matches(active, _fgProcess)
                    ? _fgGdi : ResolveRunningMonitor(active);
                if (activeGdi != null) _lastGdiForProfile[active.Id] = activeGdi;
            }
        }
        else mode = SwitchMode.Paused;

        var applied = active ?? def;
        var baseMode = mode;

        // 2) A live preview from the editor temporarily overrides it (never the panic reset).
        if (PreviewProfile != null && !PanicActive)
        {
            active = PreviewProfile;
            activeGdi = DisplayManager.GdiNameForWindow(Native.GetForegroundWindow());
            mode = SwitchMode.Preview;
        }

        if (activeGdi != null && !Engine.States.Any(s => string.Equals(s.Display.GdiName, activeGdi, StringComparison.OrdinalIgnoreCase))) activeGdi = null;

        // Each profile picks its own monitors. The Default profile's monitors are ChromaSwitch's;
        // a game/app profile can also borrow others while it's on, and they get their own colors back after.
        var targets = new Dictionary<string, ColorSettings>(StringComparer.OrdinalIgnoreCase);
        foreach (var st in Engine.States)
        {
            var d = st.Display;
            bool byDefault = CoveredByDefault(d);
            bool byActive = !PanicActive && active != null && !active.IsDefault && Targets(active, d, activeGdi);
            if (!byDefault && !byActive && !(PanicActive && _controlled.Contains(d.GdiName)))
            {
                // Handed back: borrowed monitors get exactly what they had; ones the Default profile let go of keep its look.
                if (_controlled.Remove(d.GdiName))
                    Engine.Release(d.GdiName, _borrowed.Remove(d.GdiName, out var own) ? own : ReleasedDesktopColor(def, d.Id));
                continue;
            }
            if (byDefault) _borrowed.Remove(d.GdiName);
            else if (!_controlled.Contains(d.GdiName))
            {
                // Remember the user's own look before borrowing it (and fade from it, not from a stale value).
                var own = Engine.Capture(d.GdiName);
                _borrowed[d.GdiName] = own;
                st.Current = own.Clone();
            }
            _controlled.Add(d.GdiName);

            var colorProfile = active is { IsDefault: false } && Targets(active, d, activeGdi) ? active : def;
            bool previewColor = mode == SwitchMode.Preview && active?.Id == colorProfile.Id
                && (_previewDisplayId == null || string.Equals(_previewDisplayId, d.Id, StringComparison.OrdinalIgnoreCase));
            targets[d.GdiName] = PanicActive ? ColorSettings.Neutral : _editorColors.Resolve(colorProfile, d.Id, previewColor);
        }
        foreach (var gone in _controlled.Where(g => !Engine.States.Any(s => string.Equals(s.Display.GdiName, g, StringComparison.OrdinalIgnoreCase))).ToList())
        {
            _controlled.Remove(gone);
            _borrowed.Remove(gone);
        }
        _evaluated = true;
        Engine.SetTargets(targets, animate, force);

        var newActive = active ?? def;
        bool changed = newActive.Id != ActiveProfile.Id || mode != Mode || applied.Id != AppliedProfile.Id || baseMode != AppliedMode;
        var previousApplied = AppliedProfile;
        ActiveProfile = newActive;
        Mode = mode;
        AppliedProfile = applied;
        AppliedMode = baseMode;
        if (changed)
        {
            Logger.Info($"Applied: {applied.Name} ({baseMode}){(mode == SwitchMode.Preview ? $", previewing {newActive.Name}" : "")}{(_fgProcess != null ? $" fg={_fgProcess.ExeName}" : "")}");
            if (Settings.ShowOsd && mode is SwitchMode.Auto or SwitchMode.Manual && previousApplied.Id != applied.Id)
                OsdRequested?.Invoke(applied.Name, applied.IsDefault ? "Default colors restored" : applied.Color.Describe(), activeGdi);
            UpdateTray();
            StatusChanged?.Invoke();
        }
    }

    /// <summary>
    /// Monitors ChromaSwitch is touching right now: the Default profile's, plus any the active
    /// game/app profile borrowed. The rest are left for the user to adjust themselves.
    /// </summary>
    public bool IsControlled(DisplayInfo d) => _evaluated ? _controlled.Contains(d.GdiName) : CoveredByDefault(d);

    /// <summary>The Default profile's monitors (main monitor unless the user chose otherwise).</summary>
    public ColorSettings MainDesktopColor => Engine.States.FirstOrDefault(s => s.Display.IsPrimary) is { } primary
        ? Settings.Default.ColorFor(primary.Display.Id) : Settings.Default.Color;

    public bool CoveredByDefault(DisplayInfo d)
    {
        var def = Settings.Default;
        if (def.DesktopManagement.TryGetValue(d.Id, out var managed)) return managed;
        return def.Target switch
        {
            MonitorTarget.All => true,
            // Picked monitors; if none of them is plugged in right now, fall back to the main one.
            MonitorTarget.Selected when def.MonitorIds.Count > 0 &&
                (Engine == null || Engine.States.Any(s => def.MonitorIds.Contains(s.Display.Id, StringComparer.OrdinalIgnoreCase)))
                => def.MonitorIds.Contains(d.Id, StringComparer.OrdinalIgnoreCase),
            _ => d.IsPrimary || !(Engine?.States.Any(s => s.Display.IsPrimary) ?? true), // main monitor (or every one if Windows reports none)
        };
    }

    readonly HashSet<string> _controlled = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Monitors a game/app profile borrowed, with the colors they had before (restored after).</summary>
    readonly Dictionary<string, ColorSettings> _borrowed = new(StringComparer.OrdinalIgnoreCase);
    bool _evaluated;

    /// <summary>Copy of the borrowed monitors' own colors, for the crash handler.</summary>
    public IReadOnlyDictionary<string, ColorSettings> BorrowedLooks
    {
        get { try { return _borrowed.ToDictionary(k => k.Key, k => k.Value.Clone(), StringComparer.OrdinalIgnoreCase); } catch { return new Dictionary<string, ColorSettings>(); } }
    }

    internal static ColorSettings ReleasedDesktopColor(Profile desktop, string displayId) =>
        desktop.DesktopManagement.TryGetValue(displayId, out var enabled) && !enabled
            ? ColorSettings.Neutral : desktop.ColorFor(displayId);

    internal static ColorSettings DesktopOrGameColor(Profile desktop, Profile? active, DisplayInfo display, string? gameDisplay, bool reset)
    {
        if (reset) return ColorSettings.Neutral;
        if (active is { IsDefault: false } && Targets(active, display, gameDisplay)) return active.Color;
        return desktop.ColorFor(display.Id);
    }

    internal static bool Targets(Profile p, DisplayInfo d, string? gameGdi) => SwitchingPolicy.Targets(p, d, gameGdi);

    string? ResolveRunningMonitor(Profile profile)
    {
        var pids = _processes.Running.Where(p => RuleMatcher.Matches(profile, p)).Select(p => p.Pid).ToHashSet();
        string? found = null;
        Native.EnumWindows((hwnd, _) =>
        {
            Native.GetWindowThreadProcessId(hwnd, out var pid);
            if (!RunningApps.IsAppWindow(hwnd)) return true;
            if (!pids.Contains(pid) && (pids.Count > 0 || ProcessInfo.FromWindow(hwnd) is not { } process || !RuleMatcher.Matches(profile, process))) return true;
            found = DisplayManager.GdiNameForWindow(hwnd);
            return found == null;
        }, IntPtr.Zero);
        if (found != null) return found;
        return _lastGdiForProfile.TryGetValue(profile.Id, out var remembered)
            && Engine.States.Any(s => string.Equals(s.Display.GdiName, remembered, StringComparison.OrdinalIgnoreCase))
            ? remembered : null;
    }

    public string StatusText => Mode switch
    {
        SwitchMode.Reset => "Emergency reset — neutral colors",
        SwitchMode.Preview => $"Previewing {ActiveProfile.Name}",
        SwitchMode.Manual when FilterOff => "Game filter off",
        SwitchMode.Manual => $"Forced · {ActiveProfile.Name}",
        SwitchMode.Paused => "Auto-switching paused",
        _ => $"Auto · {ActiveProfile.Name}",
    };

    // ───────────────────────── public actions ─────────────────────────

    /// <summary>Live preview of a profile being edited (null = stop previewing).</summary>
    public void SetPreview(Profile? profile, string? displayId = null)
    {
        if (ReferenceEquals(PreviewProfile, profile) && _previewDisplayId == displayId && !_editorChanged) return;
        _editorChanged = false;
        PreviewProfile = profile;
        _previewDisplayId = displayId;
        // Preview must not silently cancel an emergency reset.
        OnForegroundChanged(Native.GetForegroundWindow(), evaluate: false);
        Evaluate(animate: true);
    }

    /// <summary>Called after a profile's values change in the editor.</summary>
    public void ProfileEdited(Profile profile, bool structural)
    {
        Store.Save();
        if (structural)
        {
            if (!profile.Enabled && ManualOverride == profile.Id) ManualOverride = null;
            RuleMatcher.InvalidateFolderCache();
            UpdateProcessWatcher();
            RegisterHotkeys();
        }
        Evaluate(animate: false);
    }

    public void ProfilesChanged()
    {
        Store.Save();
        RuleMatcher.InvalidateFolderCache();
        UpdateProcessWatcher();
        RegisterHotkeys();
        if (ManualOverride is Guid id && Settings.Profiles.All(p => p.Id != id || !p.Enabled)) ManualOverride = null;
        if (PreviewProfile != null && Settings.Profiles.All(p => p.Id != PreviewProfile.Id)) PreviewProfile = null;
        Evaluate(animate: true);
        UpdateTray();
    }

    public void SettingsChanged()
    {
        Engine.TransitionMs = Settings.TransitionMs;
        Engine.Enforce = Settings.Enforce;
        bool swChanged = Engine.SoftwareSaturationEnabled != Settings.SoftwareSaturation;
        Engine.SoftwareSaturationEnabled = Settings.SoftwareSaturation;
        StartupManager.Set(Settings.StartWithWindows);
        Store.Save();
        RegisterHotkeys();
        Evaluate(animate: false, force: swChanged);
        UpdateTray();
        StatusChanged?.Invoke();
    }

    public void SetAutoSwitch(bool on)
    {
        Settings.AutoSwitch = on;
        Store.Save();
        Evaluate(animate: true);
        StatusChanged?.Invoke();
        UpdateTray();
    }

    public void ForceProfile(Guid? id)
    {
        PanicActive = false;
        ManualOverride = id;
        _manualGdi = _fgGdi;
        PreviewProfile = null;
        Evaluate(animate: true);
        UpdateTray();
    }

    /// <summary>True while the game filter is switched off (Default forced on for this session).</summary>
    public bool FilterOff => ManualOverride == Settings.Default.Id;

    /// <summary>
    /// Game filter on/off: switches to your Default colors, press again to bring the game's
    /// colors back. Temporary — nothing is saved, so a restart always starts with the filter on.
    /// </summary>
    public void ToggleFilter()
    {
        if (FilterOff)
        {
            ForceProfile(null);
            OsdRequested?.Invoke("Game filter on", "Your game colors are back", _fgGdi);
        }
        else
        {
            ForceProfile(Settings.Default.Id);
            OsdRequested?.Invoke("Game filter off", "Default colors · press again to turn it back on", _fgGdi);
        }
        StatusChanged?.Invoke();
    }

    public void CycleProfiles()
    {
        var list = Settings.Profiles.Where(p => p.Enabled).ToList();
        if (list.Count == 0) return;
        PanicActive = false;
        int idx = ManualOverride is Guid id ? list.FindIndex(p => p.Id == id) : -1;
        if (idx + 1 >= list.Count)
        {
            ManualOverride = null;
            Evaluate(animate: true);
            OsdRequested?.Invoke("Automatic", "Profiles follow your games", _fgGdi);
        }
        else
        {
            ManualOverride = list[idx + 1].Id;
            Evaluate(animate: true);
            OsdRequested?.Invoke(list[idx + 1].Name, "Manual override · press again to cycle", _fgGdi);
        }
        UpdateTray();
    }

    public void Panic()
    {
        PanicActive = !PanicActive;
        if (PanicActive) { ManualOverride = null; PreviewProfile = null; }
        Evaluate(animate: false, force: true);
        OsdRequested?.Invoke(PanicActive ? "Colors reset to neutral" : "Colors restored",
            PanicActive ? "Press the reset hotkey again to restore" : "Back to your profiles", _fgGdi);
        UpdateTray();
        StatusChanged?.Invoke();
    }

    public void ToggleProfileHotkey(Profile p)
    {
        if (ManualOverride == p.Id)
        {
            ForceProfile(null);
            OsdRequested?.Invoke("Automatic", "Profiles follow your games", _fgGdi);
        }
        else
        {
            ForceProfile(p.Id);
            OsdRequested?.Invoke(p.Name, "Manual override · press again for automatic", _fgGdi);
        }
    }

    // ───────────────────────── reference screenshots ─────────────────────────

    Guid? _armedCapture;
    bool _capturing;

    /// <summary>Profile waiting for its reference shot (set by "Capture from game/app").</summary>
    public Guid? ArmedCapture => _armedCapture;
    public event Action? CaptureArmedChanged;
    /// <summary>Raised after a reference image was saved: (profile id, was it requested from the editor).</summary>
    public event Action<Guid, bool>? ReferenceCaptured;

    public string ReferencePath(Guid profileId) => Path.Combine(Store.DataDir, "references", profileId.ToString("N") + ".png");

    public void ArmCapture(Guid? profileId)
    {
        _armedCapture = profileId;
        CaptureArmedChanged?.Invoke();
    }

    /// <summary>
    /// Saves a full-resolution screenshot of the focused game/app's monitor as a profile's reference:
    /// the profile waiting for one, else the profile matching the focused app, else Default.
    /// </summary>
    public void CaptureReference()
    {
        if (_capturing) return;
        var hwnd = Native.GetForegroundWindow();
        var proc = ProcessInfo.FromWindow(hwnd);
        string? gdi = DisplayManager.GdiNameForWindow(hwnd);
        if (proc != null && proc.Pid == Environment.ProcessId)
        {
            OsdRequested?.Invoke("Switch to your game or app first", $"Then press {Settings.CaptureHotkey}", gdi);
            return;
        }

        bool armed = _armedCapture != null;
        var profile = (armed ? Settings.Profiles.FirstOrDefault(p => p.Id == _armedCapture) : null)
                      ?? (proc != null ? FindMatch(proc, focusedOnly: false) : null)
                      ?? Settings.Default;
        var display = Engine.States.Select(s => s.Display).FirstOrDefault(d => string.Equals(d.GdiName, gdi, StringComparison.OrdinalIgnoreCase))
                      ?? Engine.States.Select(s => s.Display).FirstOrDefault(d => d.IsPrimary)
                      ?? Engine.States.FirstOrDefault()?.Display;
        if (display == null) return;

        _capturing = true;
        var frame = ScreenCapture.Capture(display);
        if (frame == null || frame.IsBlank)
        {
            _capturing = false;
            Logger.Warn($"Reference capture failed or blank ({frame?.Method ?? "no frame"}) for {proc?.ExeName}");
            OsdRequested?.Invoke("Couldn't capture this screen", "The app may block screenshots, or uses exclusive fullscreen. Try borderless.", display.GdiName);
            return;
        }

        var path = ReferencePath(profile.Id);
        var profileId = profile.Id;
        var name = profile.Name;
        Task.Run(() => frame.SavePng(path)).ContinueWith(t => _dispatcher.BeginInvoke(() =>
        {
            _capturing = false;
            if (t.Exception != null)
            {
                Logger.Error("Saving reference failed", t.Exception);
                OsdRequested?.Invoke("Couldn't save the screenshot", "Check the log for details", display.GdiName);
                return;
            }
            Logger.Info($"Reference captured for '{name}' via {frame.Method} ({frame.Width}x{frame.Height})");
            if (armed) ArmCapture(null);
            OsdRequested?.Invoke("Reference captured", $"{name} · {frame.Width}×{frame.Height}", display.GdiName);
            ReferenceCaptured?.Invoke(profileId, armed);
        }));
    }

    public bool UnlockGammaRange()
    {
        bool ok = GammaController.UnlockRange();
        Engine.ReapplyAll();
        Evaluate(animate: false, force: true);
        StatusChanged?.Invoke();
        return ok;
    }

    public void RequestExit() => ExitRequested?.Invoke();
    public void ShowWindow() => ShowWindowRequested?.Invoke();

    // ───────────────────────── plumbing ─────────────────────────

    void UpdateProcessWatcher()
        => _processes.Enabled = Settings.Profiles.Any(p => !p.IsDefault && p.Enabled && p.Activation == ActivationMode.Running && p.Rules.Count > 0);

    public void RegisterHotkeys()
    {
        _hotkeys.UnregisterAll();
        HotkeyConflicts.Clear();
        void Reg(Hotkey? hk, string name, Action a) { if (!_hotkeys.Register(hk, () => _dispatcher.BeginInvoke(a))) HotkeyConflicts.Add($"{name} ({hk})"); }
        Reg(Settings.ToggleAutoHotkey, "Game filter on/off", ToggleFilter);
        Reg(Settings.CycleHotkey, "Cycle profiles", CycleProfiles);
        Reg(Settings.PanicHotkey, "Emergency reset", Panic);
        Reg(Settings.CaptureHotkey, "Capture reference shot", CaptureReference);
        foreach (var p in Settings.Profiles.Where(p => p.Hotkey != null))
        {
            var profile = p;
            Reg(p.Hotkey, p.Name, () => ToggleProfileHotkey(profile));
        }
        _hotkeys.Commit();
    }

    /// <summary>Stops all shortcuts while the user records a new one, so pressing an existing combo records it instead of firing.</summary>
    public void SuspendHotkeys(bool suspend)
    {
        if (suspend)
        {
            _hotkeys.UnregisterAll();
            _hotkeys.Commit();
        }
        else RegisterHotkeys();
    }

    void OnSystemDisplayChanged(object? s, EventArgs e) => _dispatcher.BeginInvoke(() => { _displayDebounce.Stop(); _displayDebounce.Start(); });

    int _displayRefreshGeneration;

    async void OnDisplaysChanged()
    {
        if (_disposed) return;
        int generation = ++_displayRefreshGeneration;
        Logger.Info("Display configuration changed — re-applying");
        var before = Engine.States.ToDictionary(s => s.Display.GdiName, s => s.Display.Id, StringComparer.OrdinalIgnoreCase);
        Engine.RefreshDisplays();
        foreach (var st in Engine.States)
            if (before.TryGetValue(st.Display.GdiName, out var oldId) && !string.Equals(oldId, st.Display.Id, StringComparison.OrdinalIgnoreCase))
            {
                _controlled.Remove(st.Display.GdiName);
                _borrowed.Remove(st.Display.GdiName);
            }
        foreach (var (profileId, oldGdi) in _lastGdiForProfile.ToList())
        {
            var stableId = before.GetValueOrDefault(oldGdi);
            var current = Engine.States.FirstOrDefault(s => string.Equals(s.Display.Id, stableId, StringComparison.OrdinalIgnoreCase));
            if (current == null) _lastGdiForProfile.Remove(profileId);
            else _lastGdiForProfile[profileId] = current.Display.GdiName;
        }
        _fgGdi = DisplayManager.GdiNameForWindow(_fgHwnd);
        Evaluate(animate: false, force: true);
        StatusChanged?.Invoke();
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (Engine.Nvcp == null || !Engine.States.Any(s => s.NativeVibrance && s.Vendor == Engine.Nvidia && !s.Display.IsHdr && !s.NvcpGamma)) break;
            await Task.Delay(2000);
            if (_disposed || generation != _displayRefreshGeneration) return;
            Logger.Info($"Retrying NVIDIA monitor discovery ({attempt + 1}/3)");
            Engine.RefreshDisplays();
            Evaluate(animate: false, force: true);
            StatusChanged?.Invoke();
        }
    }

    void OnPowerModeChanged(object? s, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume) return;
        _dispatcher.BeginInvoke(async () =>
        {
            await Task.Delay(2500);
            Logger.Info("Resumed from sleep — re-applying");
            OnDisplaysChanged();
        });
    }

    void OnSessionSwitch(object? s, SessionSwitchEventArgs e)
    {
        if (e.Reason is not (SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect)) return;
        _dispatcher.BeginInvoke(async () =>
        {
            await Task.Delay(1000);
            Logger.Info($"Session {e.Reason} — re-applying");
            OnDisplaysChanged();
        });
    }

    void UpdateTray() => _tray?.SetTooltip($"ChromaSwitch — {StatusText}");

    IEnumerable<ToolStripItem> BuildTrayMenu()
    {
        yield return new ToolStripMenuItem(StatusText) { Enabled = false };
        yield return new ToolStripSeparator();

        var filter = new ToolStripMenuItem("Game filter off") { Checked = FilterOff, ShortcutKeyDisplayString = Settings.ToggleAutoHotkey?.ToString() };
        filter.Click += (_, _) => ToggleFilter();
        yield return filter;

        var auto = new ToolStripMenuItem("Automatic switching") { Checked = Settings.AutoSwitch };
        auto.Click += (_, _) => SetAutoSwitch(!Settings.AutoSwitch);
        yield return auto;

        var apply = new ToolStripMenuItem("Apply profile");
        var automatic = new ToolStripMenuItem("Automatic (follow games)") { Checked = ManualOverride == null && !PanicActive };
        automatic.Click += (_, _) => ForceProfile(null);
        apply.DropDownItems.Add(automatic);
        apply.DropDownItems.Add(new ToolStripSeparator());
        foreach (var p in Settings.Profiles)
        {
            var profile = p;
            var item = new ToolStripMenuItem(p.Name + (p.Hotkey != null ? $"    {p.Hotkey}" : "")) { Checked = ManualOverride == p.Id, Enabled = p.Enabled };
            item.Click += (_, _) => ForceProfile(profile.Id);
            apply.DropDownItems.Add(item);
        }
        yield return apply;

        var reset = new ToolStripMenuItem(PanicActive ? "Restore profiles" : "Reset to neutral colors") { ShortcutKeyDisplayString = Settings.PanicHotkey?.ToString() };
        reset.Click += (_, _) => Panic();
        yield return reset;

        yield return new ToolStripSeparator();
        var open = new ToolStripMenuItem("Open ChromaSwitch") { Font = new System.Drawing.Font("Segoe UI", 9.5f, System.Drawing.FontStyle.Bold) };
        open.Click += (_, _) => ShowWindowRequested?.Invoke();
        yield return open;
        var exit = new ToolStripMenuItem("Exit");
        exit.Click += (_, _) => ExitRequested?.Invoke();
        yield return exit;
    }

    /// <summary>Leaves the screen in a sane state. Safe to call more than once.</summary>
    public void Shutdown()
    {
        if (_disposed) return;
        try
        {
            Store.Flush();
            PreviewProfile = null;
            ManualOverride = null;
            PanicActive = false;
            // Borrowed monitors get their own colors back; the rest get the exit look.
            foreach (var (gdi, own) in _borrowed.ToList()) { Engine.Release(gdi, own); _controlled.Remove(gdi); }
            _borrowed.Clear();
            var targets = Engine.States.ToDictionary(s => s.Display.GdiName,
                s => Settings.OnExit == ExitBehavior.ResetNeutral ? ColorSettings.Neutral : Settings.Default.ColorFor(s.Display.Id), StringComparer.OrdinalIgnoreCase);
            Engine.SetTargets(targets, animate: false, force: true);
            Logger.Info($"Exit: applied {(Settings.OnExit == ExitBehavior.ResetNeutral ? "neutral" : "Default")} colors");
        }
        catch (Exception ex) { Logger.Error("Shutdown restore failed", ex); }
        Dispose();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SystemEvents.DisplaySettingsChanged -= OnSystemDisplayChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _fgDebounce.Stop();
        _displayDebounce.Stop();
        _foreground.Dispose();
        _processes.Dispose();
        _hotkeys.Dispose();
        _tray?.Dispose();
        Engine.Dispose();
    }
}
