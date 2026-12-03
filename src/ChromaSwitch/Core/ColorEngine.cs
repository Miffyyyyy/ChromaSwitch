using System.Windows.Threading;
using ChromaSwitch.Core.Vendors;
using ChromaSwitch.Services;

namespace ChromaSwitch.Core;

/// <summary>Live per-display state tracked by the engine.</summary>
public sealed class DisplayState
{
    public required DisplayInfo Display { get; set; }
    public ColorSettings Current { get; set; } = new();
    public ColorSettings From { get; set; } = new();
    public ColorSettings Target { get; set; } = new();
    public ushort[]? ExpectedRamp { get; set; }
    public GammaResult Gamma { get; set; } = GammaResult.Applied;
    public double GammaStrength { get; set; } = 1;
    public IVendorColor? Vendor { get; set; }
    public bool NativeVibrance { get; set; }
    public bool NativeHue { get; set; }
    /// <summary>Brightness/contrast/gamma go through the NVIDIA Control Panel's own setting (no Windows ramp).</summary>
    public bool NvcpGamma { get; set; }
    public readonly Queue<DateTime> Overrides = new();
    public DateTime BackoffUntil { get; set; }
}

/// <summary>
/// Applies color settings to monitors. Runs entirely on the UI thread (the Magnification API
/// requires it, and every call here is fast), with eased transitions and self-healing enforcement.
/// </summary>
public sealed class ColorEngine : IDisposable
{
    readonly Dispatcher _dispatcher;
    readonly DispatcherTimer _animTimer;
    readonly DispatcherTimer _enforceTimer;
    readonly Dictionary<string, DisplayState> _states = new(StringComparer.OrdinalIgnoreCase);
    DateTime _animStart;
    int _animDuration;
    bool _animating;

    public NvidiaColor Nvidia { get; }
    /// <summary>NVIDIA Control Panel's own brightness/contrast/gamma (null when unavailable).</summary>
    public NvcpColor? Nvcp { get; }
    public AmdColor Amd { get; }
    public SoftwareColor Software { get; } = new();

    /// <summary>
    /// Which monitors ChromaSwitch is allowed to touch. Everything else is the user's: never
    /// written, enforced, reset or restored.
    /// </summary>
    public Func<DisplayInfo, bool> IsControlled { get; set; } = _ => true;
    bool Controlled(DisplayState st) => IsControlled(st.Display);

    public bool SoftwareSaturationEnabled { get; set; }
    public int TransitionMs { get; set; } = 300;
    public bool Enforce { get; set; } = true;
    public bool Suspended { get; private set; }

    /// <summary>Raised when capabilities or apply results change (gamma limited, display added…).</summary>
    public event Action? StateChanged;
    /// <summary>Raised with a human-readable message when something needs the user's attention.</summary>
    public event Action<string>? Notice;

    public IReadOnlyCollection<DisplayState> States => _states.Values;

    public ColorEngine(Dispatcher dispatcher, Func<DisplayInfo, bool>? isControlled = null)
    {
        _dispatcher = dispatcher;
        if (isControlled != null) IsControlled = isControlled;
        Nvidia = new NvidiaColor();
        if (Nvidia.Available)
        {
            var nvcp = new NvcpColor();
            Nvcp = nvcp.Available ? nvcp : null;
        }
        Amd = new AmdColor();
        _animTimer = new DispatcherTimer(DispatcherPriority.Render, dispatcher) { Interval = TimeSpan.FromMilliseconds(15) };
        _animTimer.Tick += (_, _) => AnimationTick();
        _enforceTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(2.5) };
        _enforceTimer.Tick += (_, _) => EnforceTick();
        RefreshDisplays();
        _enforceTimer.Start();
    }

    // ───────────────────────── displays ─────────────────────────

    public void RefreshDisplays()
    {
        Nvidia.Refresh();
        Amd.Refresh();
        var displays = DisplayManager.Enumerate();
        Nvcp?.Map(displays.Where(d => Nvidia.SupportsVibrance(d.GdiName)).Select(d => (d.GdiName, d.FriendlyName)).ToList(), Nvidia);
        var alive = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in displays)
        {
            alive.Add(d.GdiName);
            if (!_states.TryGetValue(d.GdiName, out var st) || !string.Equals(st.Display.Id, d.Id, StringComparison.OrdinalIgnoreCase))
            {
                st = new DisplayState { Display = d };
                st.Current = Capture(d.GdiName);
                st.From = st.Current.Clone();
                st.Target = st.Current.Clone();
                _states[d.GdiName] = st;
            }
            st.Display = d;
            st.Vendor = PickVendor(d.GdiName);
            st.NativeVibrance = st.Vendor?.SupportsVibrance(d.GdiName) == true;
            st.NativeHue = st.Vendor?.SupportsHue(d.GdiName) == true;
            bool nvcp = UsesNvcp(d.GdiName) && !d.IsHdr;
            if (nvcp && !st.NvcpGamma && Controlled(st))
            {
                // Hand gamma over to NVIDIA: drop any Windows ramp so nothing stacks on top.
                var ramp = GammaController.Read(d.GdiName);
                if (ramp != null && !GammaMath.IsIdentity(ramp)) GammaController.Apply(d.GdiName, GammaMath.IdentityRamp(), out _, out _);
                st.ExpectedRamp = null;
                st.Gamma = GammaResult.Applied;
                st.GammaStrength = 1;
            }
            st.NvcpGamma = nvcp;
        }
        foreach (var gone in _states.Keys.Where(k => !alive.Contains(k)).ToList()) _states.Remove(gone);
        Logger.Info("Displays: " + string.Join(", ", _states.Values.Select(s =>
            $"{s.Display.ShortGdiName}='{s.Display.Label}' [{s.Display.AdapterName}] vib={(s.NativeVibrance ? s.Vendor!.VendorName : "no")} bcg={(s.NvcpGamma ? "NVCP" : "ramp")} hdr={s.Display.IsHdr}")));
        StateChanged?.Invoke();
    }

    IVendorColor? PickVendor(string gdi)
    {
        if (Nvidia.Available && Nvidia.SupportsVibrance(gdi)) return Nvidia;
        if (Amd.Available && Amd.SupportsVibrance(gdi)) return Amd;
        return null;
    }

    /// <summary>
    /// NVIDIA monitors whose NVCP address was confirmed use NVCP's own setting; any monitor that
    /// couldn't be confirmed (or isn't on NVIDIA) keeps the Windows ramp.
    /// </summary>
    bool UsesNvcp(string gdi) => Nvcp?.Has(gdi) == true;

    public bool AnyNvcpGamma => _states.Values.Any(s => s.NvcpGamma);

    public bool AnyNativeVibrance => _states.Values.Any(s => s.NativeVibrance);
    public bool AllNativeVibrance => _states.Count > 0 && _states.Values.All(s => s.NativeVibrance);

    /// <summary>Whether software saturation is in effect (enabled and no monitor has a native control).</summary>
    public bool SoftwareSaturationActive => SoftwareSaturationEnabled && !AnyNativeVibrance && _states.Count > 0;

    public bool VibranceAvailable => AnyNativeVibrance || SoftwareSaturationActive;

    // ───────────────────────── capture ─────────────────────────

    /// <summary>Reads what is currently on a monitor and expresses it as NVCP-style values.</summary>
    public ColorSettings Capture(string gdi)
    {
        var s = new ColorSettings();
        try
        {
            var ramp = GammaController.Read(gdi);
            if (UsesNvcp(gdi) && Nvcp!.Current(gdi) is { } cur)
            {
                s.Red = cur.r; s.Green = cur.g; s.Blue = cur.b;
            }
            else if (ramp != null && !GammaMath.IsIdentity(ramp))
            {
                s.Red = GammaMath.Fit(ramp, 0);
                s.Green = GammaMath.Fit(ramp, 1);
                s.Blue = GammaMath.Fit(ramp, 2);
            }
            var vendor = PickVendor(gdi);
            if (vendor != null)
            {
                if (vendor.GetVibrance(gdi) is double v) s.Vibrance = Math.Round(v);
                if (vendor.SupportsHue(gdi) && vendor.GetHue(gdi) is int h) s.Hue = h;
            }
            s.Sanitize();
        }
        catch (Exception ex) { Logger.Error("Capture failed", ex); }
        return s;
    }

    // ───────────────────────── applying ─────────────────────────

    /// <summary>
    /// Sets the desired look per monitor. Monitors not in the map keep their target.
    /// </summary>
    public void SetTargets(IReadOnlyDictionary<string, ColorSettings> targets, bool animate, bool force = false)
    {
        bool anyChange = false;
        foreach (var st in _states.Values)
        {
            if (!targets.TryGetValue(st.Display.GdiName, out var target)) continue;
            if (!SwitchingPolicy.NeedsTargetUpdate(st, target, _animating, force)) continue;
            st.From = st.Current.Clone();
            st.Target = target.Clone();
            st.BackoffUntil = default;
            st.Overrides.Clear();
            anyChange = true;
        }
        if (!anyChange && !force) return;

        if (animate && TransitionMs > 0 && !Suspended)
        {
            foreach (var st in _states.Values) st.From = st.Current.Clone();
            _animStart = DateTime.UtcNow;
            _animDuration = TransitionMs;
            _animating = true;
            if (!_animTimer.IsEnabled) _animTimer.Start();
            AnimationTick();
        }
        else
        {
            _animating = false;
            _animTimer.Stop();
            foreach (var st in _states.Values) ApplyTo(st, st.Target, force);
            ApplySoftware();
            StateChanged?.Invoke();
        }
    }

    void AnimationTick()
    {
        double t = Math.Clamp((DateTime.UtcNow - _animStart).TotalMilliseconds / Math.Max(1, _animDuration), 0, 1);
        double eased = 1 - Math.Pow(1 - t, 3); // ease-out cubic
        foreach (var st in _states.Values)
        {
            var step = t >= 1 ? st.Target : ColorSettings.Lerp(st.From, st.Target, eased);
            ApplyTo(st, step, force: false);
        }
        ApplySoftware();
        if (t >= 1)
        {
            _animating = false;
            _animTimer.Stop();
            StateChanged?.Invoke();
        }
    }

    void ApplyTo(DisplayState st, ColorSettings s, bool force)
    {
        if (Suspended || !Controlled(st)) return;
        Write(st, s, force);
    }

    /// <summary>
    /// One last write to a monitor ChromaSwitch is letting go of (so a game look doesn't stay on it);
    /// after this it's never touched again until it's controlled again.
    /// </summary>
    public void Release(string gdi, ColorSettings look)
    {
        if (Suspended || !_states.TryGetValue(gdi, out var st)) return;
        st.From = look.Clone();
        st.Target = look.Clone();
        st.Overrides.Clear();
        if (!st.Current.SameAs(look)) Write(st, look, force: false);
        ApplySoftware();
        StateChanged?.Invoke();
    }

    void Write(DisplayState st, ColorSettings s, bool force)
    {
        var gdi = st.Display.GdiName;
        bool gammaOk = true, vibranceOk = true, hueOk = true;

        // NVIDIA: brightness/contrast/gamma straight into NVCP's own setting (GPU pipeline, no layer).
        if (st.NvcpGamma)
        {
            if ((force || !st.Current.SameGammaAs(s)) && !Nvcp!.Apply(gdi, s))
            {
                if (st.Gamma != GammaResult.Failed) Logger.Warn($"NVIDIA rejected color settings for {st.Display.ShortGdiName}");
                st.Gamma = GammaResult.Failed;
                gammaOk = false;
            }
            else st.Gamma = GammaResult.Applied;
        }
        // Everyone else: Windows gamma ramp (skipped on HDR outputs, where Windows ignores legacy ramps).
        else if (!st.Display.IsHdr && (force || !st.Current.SameGammaAs(s) || st.ExpectedRamp == null))
        {
            var ramp = GammaMath.BuildRamp(s);
            var result = GammaController.Apply(gdi, ramp, out var applied, out var strength);
            gammaOk = result != GammaResult.Failed;
            if (result != GammaResult.Failed) st.ExpectedRamp = applied;
            if (result != st.Gamma || Math.Abs(strength - st.GammaStrength) > 0.01)
            {
                st.Gamma = result;
                st.GammaStrength = strength;
                if (result == GammaResult.Limited)
                    Logger.Warn($"Gamma on {st.Display.ShortGdiName} limited by Windows to {strength:P0}");
            }
        }

        // Native vibrance / hue.
        if (st.Vendor != null)
        {
            if (st.NativeVibrance && (force || Math.Abs(st.Current.Vibrance - s.Vibrance) > 0.01))
                vibranceOk = st.Vendor.SetVibrance(gdi, s.Vibrance);
            if (st.NativeHue && (force || st.Current.Hue != s.Hue))
                hueOk = st.Vendor.SetHue(gdi, s.Hue);
        }
        var confirmed = s.Clone();
        if (!gammaOk) { confirmed.Red = st.Current.Red.Clone(); confirmed.Green = st.Current.Green.Clone(); confirmed.Blue = st.Current.Blue.Clone(); }
        if (!vibranceOk) confirmed.Vibrance = st.Current.Vibrance;
        if (!hueOk) confirmed.Hue = st.Current.Hue;
        st.Current = confirmed;
    }

    void ApplySoftware()
    {
        if (!SoftwareSaturationActive || Suspended)
        {
            Software.Reset();
            return;
        }
        // Use the look of the monitor that differs most from neutral (usually the game's).
        var pick = _states.Values
            .Where(Controlled)
            .OrderByDescending(s => Math.Abs(s.Current.Vibrance - 50) + (s.Current.Hue == 0 ? 0 : 10))
            .FirstOrDefault();
        if (pick != null) Software.Apply(pick.Current.Vibrance, pick.Current.Hue);
        else Software.Reset();
    }

    /// <summary>Forces every monitor to be re-written (after sleep, display change, unlock…).</summary>
    public void ReapplyAll()
    {
        if (Suspended) return;
        foreach (var st in _states.Values)
        {
            ApplyTo(st, st.Target, force: true);
        }
        ApplySoftware();
        StateChanged?.Invoke();
    }

    /// <summary>Immediately writes neutral driver defaults to every monitor.</summary>
    public void ResetAllNeutral()
    {
        var targets = _states.Values.ToDictionary(s => s.Display.GdiName, _ => ColorSettings.Neutral, StringComparer.OrdinalIgnoreCase);
        SetTargets(targets, animate: false, force: true);
    }

    /// <summary>
    /// Thread-agnostic last-resort restore used when the process is crashing:
    /// writes the given look straight to every monitor without timers or the dispatcher.
    /// Monitors in <paramref name="own"/> (borrowed by a game/app profile) get their own colors back instead.
    /// </summary>
    public void EmergencyRestore(Func<DisplayInfo, ColorSettings> fallback, IReadOnlyDictionary<string, ColorSettings>? own = null)
    {
        foreach (var st in _states.Values.ToList())
        {
            try
            {
                if (!Controlled(st)) continue;
                var look = own != null && own.TryGetValue(st.Display.GdiName, out var o) ? o : fallback(st.Display);
                if (st.NvcpGamma) Nvcp?.Apply(st.Display.GdiName, look);
                else if (!st.Display.IsHdr) GammaController.Apply(st.Display.GdiName, GammaMath.BuildRamp(look), out _, out _);
                if (st.NativeVibrance) st.Vendor?.SetVibrance(st.Display.GdiName, look.Vibrance);
                if (st.NativeHue) st.Vendor?.SetHue(st.Display.GdiName, look.Hue);
            }
            catch { }
        }
    }

    /// <summary>Stops touching the displays (used while the user is in NVCP etc.).</summary>
    public void Suspend(bool value) => Suspended = value;

    // ───────────────────────── enforcement ─────────────────────────

    void EnforceTick()
    {
        if (!Enforce || _animating || Suspended) return;
        var now = DateTime.UtcNow;
        foreach (var st in _states.Values)
        {
            if (now < st.BackoffUntil || !Controlled(st)) continue;
            bool overridden = !st.Current.SameAs(st.Target);
            try
            {
                // Only defend non-neutral gamma: when neutral we leave other apps (f.lux etc.) alone.
                if (!overridden && st.NvcpGamma)
                {
                    if (!st.Target.GammaIsNeutral && !Nvcp!.Matches(st.Display.GdiName, st.Target)) overridden = true;
                }
                else if (!st.Display.IsHdr && st.ExpectedRamp != null && !st.Target.GammaIsNeutral)
                {
                    var actual = GammaController.Read(st.Display.GdiName);
                    if (actual != null && GammaMath.MaxDifference(actual, st.ExpectedRamp) > 1024) overridden = true;
                }
                if (!overridden && st.NativeVibrance && st.Vendor != null && Math.Abs(st.Target.Vibrance - 50) > 0.01)
                {
                    var v = st.Vendor.GetVibrance(st.Display.GdiName);
                    if (v.HasValue && Math.Abs(v.Value - st.Target.Vibrance) > 1.5) overridden = true;
                }
            }
            catch (Exception ex) { Logger.Error("Enforce check failed", ex); }

            if (!overridden) continue;

            st.Overrides.Enqueue(now);
            while (st.Overrides.Count > 0 && now - st.Overrides.Peek() > TimeSpan.FromSeconds(20)) st.Overrides.Dequeue();
            if (st.Overrides.Count >= 4)
            {
                st.BackoffUntil = now.AddSeconds(60);
                st.Overrides.Clear();
                Logger.Warn($"Colors on {st.Display.ShortGdiName} keep being overridden — backing off for 60 s");
                Notice?.Invoke($"Another app or game keeps resetting colors on {st.Display.Label}. If it's a game, turn off its in-game gamma/brightness or use borderless mode.");
                continue;
            }
            Logger.Info($"Colors on {st.Display.ShortGdiName} were changed externally — re-applying");
            ApplyTo(st, st.Target, force: true);
        }
    }

    public void Dispose()
    {
        _animTimer.Stop();
        _enforceTimer.Stop();
        Software.Dispose();
        Nvidia.Dispose();
        Amd.Dispose();
    }
}
