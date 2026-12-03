using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ChromaSwitch.Core;
using ChromaSwitch.Detection;
using ChromaSwitch.Services;
using MColor = System.Windows.Media.Color;

namespace ChromaSwitch.ViewModels;

public sealed class MonitorChoice : ObservableObject
{
    readonly ProfileViewModel _owner;
    bool _selected;
    public string Id { get; }
    public string Label { get; }
    public string Detail { get; }
    public DisplayInfo Display { get; }
    public string DisplayCaption => Display.IsPrimary ? $"Display {Display.DisplayNumber} · Main" : $"Display {Display.DisplayNumber}";
    public bool IsEditing => _owner.SelectedDisplayId == Id;
    public void Select() => _owner.SelectDisplay(Id);
    public void RefreshTab() => Raise(nameof(IsEditing));

    public MonitorChoice(ProfileViewModel owner, DisplayInfo d, bool selected)
    {
        _owner = owner;
        Display = d;
        Id = d.Id;
        Label = $"{d.DisplayNumber}  {d.Label}";
        Detail = d.AdapterName + (d.IsPrimary ? " · Primary" : "") + (d.IsHdr ? " · HDR" : "");
        _selected = selected;
    }

    public bool IsSelected
    {
        get => _selected;
        set { if (Set(ref _selected, value)) _owner.MonitorSelectionChanged(); }
    }
}

public sealed class ProfileViewModel : ObservableObject
{
    static readonly MColor[] TileColors =
    [
        MColor.FromRgb(0x3D, 0x43, 0x5F),
        MColor.FromRgb(0x3D, 0x43, 0x5F),
        MColor.FromRgb(0x3D, 0x43, 0x5F),
        MColor.FromRgb(0x3D, 0x43, 0x5F),
        MColor.FromRgb(0x3D, 0x43, 0x5F),
        MColor.FromRgb(0x3D, 0x43, 0x5F),
    ];

    readonly MainViewModel _main;
    ColorSettings _snapshot;
    int _channel, _version;
    bool _isActive;

    AppController C => _main.Controller;
    public Profile Model { get; }

    public ProfileViewModel(MainViewModel main, Profile model)
    {
        _main = main;
        Model = model;
        _snapshot = model.Color.Clone();
        Rules = new ObservableCollection<MatchRule>(model.Rules);
        Monitors = [];
        RebuildMonitors();

        RemoveRuleCommand = new RelayCommand(p => { if (p is MatchRule r) RemoveRule(r); });
        AddExeCommand = new RelayCommand(BrowseExe);
        AddFolderCommand = new RelayCommand(BrowseFolder);
        AddRunningCommand = new RelayCommand(() => _main.AddGame.Open(this));
        ApplyTemplateCommand = new RelayCommand(p => { if (p is ColorTemplate t) ApplyColor(t.Create(), $"Applied “{t.Name}”"); });
        ResetColorCommand = new RelayCommand(() => ApplyColor(ColorSettings.Neutral, "Reset to driver defaults"));
        CopyDefaultCommand = new RelayCommand(() => ApplyColor(C.MainDesktopColor.Clone(), "Copied colors from Default"), () => !IsDefault);
        RevertCommand = new RelayCommand(() => ApplyColor(_snapshot.Clone(), "Reverted unsaved look"), () => !Color.SameAs(_snapshot));
        ClearHotkeyCommand = new RelayCommand(() => Hotkey = null);
    }

    // ───────────── identity ─────────────
    public bool IsDefault => Model.IsDefault;

    public string Name
    {
        get => Model.Name;
        set
        {
            var v = (value ?? "").Trim();
            if (v.Length == 0 || v == Model.Name) { Raise(); return; }
            Model.Name = v.Length > 64 ? v[..64] : v;
            RaiseAll(nameof(Name), nameof(Initials));
            C.ProfileEdited(Model, structural: false);
        }
    }

    public bool Enabled
    {
        get => Model.Enabled;
        set { if (Model.Enabled == value) return; Model.Enabled = value; RaiseAll(nameof(Enabled), nameof(Subtitle)); C.ProfileEdited(Model, structural: true); }
    }

    public ImageSource? Icon => IconCache.Get(Model.IconPath);
    public bool HasIcon => Icon != null;

    public string Initials
    {
        get
        {
            if (IsDefault) return "";
            var words = Model.Name.Split([' ', '-', '_', ':'], StringSplitOptions.RemoveEmptyEntries);
            var s = words.Length >= 2 ? $"{words[0][0]}{words[1][0]}" : Model.Name.Length > 1 ? Model.Name[..2] : Model.Name;
            return s.ToUpperInvariant();
        }
    }

    public Brush TileBrush
    {
        get
        {
            int h = 0;
            foreach (var ch in Model.Id.ToString()) h = h * 31 + ch;
            var color = TileColors[(int)((uint)h % TileColors.Length)];
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }

    public string Subtitle
    {
        get
        {
            if (IsDefault) return "Desktop colors";
            if (!Model.Enabled) return "Disabled";
            if (Model.Rules.Count == 0) return "No apps assigned yet";
            var first = Model.Rules.FirstOrDefault(r => r.Kind == RuleKind.ExeName)?.Value ?? Path.GetFileName(Model.Rules[0].Value);
            var more = Model.Rules.Count > 1 ? $" +{Model.Rules.Count - 1}" : "";
            return $"{first}{more} · {(Model.Activation == ActivationMode.Focused ? "when focused" : "while running")}" + (C.Engine.States.Count > 1 ? $" · {MonitorShort}" : "");
        }
    }

    public string? Source => Model.Source;

    public bool IsActive { get => _isActive; set => Set(ref _isActive, value); }

    // ───────────── color editing ─────────────
    string? _editDisplay;
    public ColorSettings Color => _editDisplay == null ? Model.Color : Model.ColorFor(_editDisplay);
    internal string? SelectedDisplayId => _editDisplay;
    public bool ManageMonitor
    {
        get => !IsDefault || Monitors.FirstOrDefault(m => m.Id == _editDisplay) is { } monitor && C.CoveredByDefault(monitor.Display);
        set
        {
            if (!IsDefault || _editDisplay == null || value == ManageMonitor) return;
            Model.DesktopManagement[_editDisplay] = value;
            C.ProfileEdited(Model, structural: true);
            Raise(nameof(ManageMonitor));
        }
    }

    internal void SelectDisplay(string? id)
    {
        if (!IsDefault) return;
        if (string.Equals(_editDisplay, id, StringComparison.OrdinalIgnoreCase)) return;
        _editDisplay = id;
        if (id != null) Model.MonitorColors.TryAdd(id, Model.Color.Clone());
        TakeSnapshot();
        _version++;
        RaiseColor();
        Raise(nameof(Color));
        Raise(nameof(ManageMonitor));
        foreach (var monitor in Monitors) monitor.RefreshTab();
        if (ReferenceEquals(_main.Selected, this)) _main.RefreshPreview();
    }

    public int ColorVersion => _version;
    public string ColorSummary => Color.Describe();

    /// <summary>0 = all channels, 1 = red, 2 = green, 3 = blue.</summary>
    public int Channel
    {
        get => _channel;
        set { if (Set(ref _channel, value)) RaiseColor(); }
    }

    public bool ChannelAll { get => _channel == 0; set { if (value) Channel = 0; } }
    public bool ChannelRed { get => _channel == 1; set { if (value) Channel = 1; } }
    public bool ChannelGreen { get => _channel == 2; set { if (value) Channel = 2; } }
    public bool ChannelBlue { get => _channel == 3; set { if (value) Channel = 3; } }

    ChannelValues Primary => _channel switch { 2 => Color.Green, 3 => Color.Blue, _ => Color.Red };
    IEnumerable<ChannelValues> Editing => _channel == 0 ? [Color.Red, Color.Green, Color.Blue] : [Primary];

    public Brush ChannelBrush => _channel switch
    {
        1 => (Brush)Application.Current.FindResource("RedChannelBrush"),
        2 => (Brush)Application.Current.FindResource("GreenChannelBrush"),
        3 => (Brush)Application.Current.FindResource("BlueChannelBrush"),
        _ => (Brush)Application.Current.FindResource("AccentBrush"),
    };

    public bool ChannelsDiffer => _channel == 0 && !(Color.Red.SameAs(Color.Green) && Color.Green.SameAs(Color.Blue));

    public double Brightness
    {
        get => Primary.Brightness;
        set { var v = Math.Round(Math.Clamp(value, 0, 100)); foreach (var c in Editing) c.Brightness = v; ColorEdited(); }
    }

    public double Contrast
    {
        get => Primary.Contrast;
        set { var v = Math.Round(Math.Clamp(value, 0, 100)); foreach (var c in Editing) c.Contrast = v; ColorEdited(); }
    }

    public double Gamma
    {
        get => Primary.Gamma;
        set { var v = Math.Round(Math.Clamp(value, ChannelValues.MinGamma, ChannelValues.MaxGamma), 2); foreach (var c in Editing) c.Gamma = v; ColorEdited(); }
    }

    public double Vibrance
    {
        get => Color.Vibrance;
        set { Color.Vibrance = Math.Round(Math.Clamp(value, 0, 100)); ColorEdited(); }
    }

    public double Hue
    {
        get => Color.Hue;
        set { Color.Hue = (int)Math.Round(Math.Clamp(value, 0, 359)); ColorEdited(); }
    }

    void ColorEdited()
    {
        _version++;
        RaiseColor();
        _main.MarkEditing(this);
        C.ProfileEdited(Model, structural: false);
    }

    void RaiseColor() => RaiseAll(nameof(Brightness), nameof(Contrast), nameof(Gamma), nameof(Vibrance), nameof(Hue), nameof(ColorVersion),
        nameof(ColorSummary), nameof(ChannelBrush), nameof(ChannelsDiffer), nameof(ChannelAll), nameof(ChannelRed), nameof(ChannelGreen), nameof(ChannelBlue));

    void ApplyColor(ColorSettings s, string toast)
    {
        s.Sanitize();
        Color.Red = s.Red; Color.Green = s.Green; Color.Blue = s.Blue;
        Color.Vibrance = s.Vibrance; Color.Hue = s.Hue;
        ColorEdited();
        _main.ShowToast(toast);
    }

    // ───────────── reference screenshot ─────────────
    BitmapSource? _reference;
    bool _referenceLoaded, _showReference = true;
    DateTime? _referenceTime;

    string ReferenceFile => C.ReferencePath(Model.Id);

    /// <summary>Editor-sized reference image, loaded on first use so the tray app stays light.</summary>
    public BitmapSource? Reference { get { EnsureReference(); return _reference; } }
    public bool HasReference { get { EnsureReference(); return _reference != null; } }
    public bool ShowReference { get => _showReference && HasReference; set { _showReference = value; RaiseAll(nameof(ShowReference), nameof(ShowTestPattern)); } }
    public bool ShowTestPattern { get => !ShowReference; set { if (value) ShowReference = false; } }
    public string ReferenceInfo => _referenceTime is DateTime t ? $"Captured {t:d MMM, HH:mm}" : "";

    void EnsureReference()
    {
        if (_referenceLoaded) return;
        _referenceLoaded = true;
        _reference = LoadImage(ReferenceFile, 960);
        _referenceTime = _reference != null ? File.GetLastWriteTime(ReferenceFile) : null;
    }

    static BitmapSource? LoadImage(string path, int decodeWidth)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad; // don't keep the file locked
            bi.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bi.UriSource = new Uri(path);
            if (decodeWidth > 0) bi.DecodePixelWidth = decodeWidth;
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch (Exception ex) { Logger.Warn($"Couldn't load reference image: {ex.Message}"); return null; }
    }

    /// <summary>Full-resolution image for the fullscreen preview.</summary>
    public BitmapSource? LoadFullReference() => LoadImage(ReferenceFile, 0);

    public void ReloadReference()
    {
        _referenceLoaded = false;
        _showReference = true;
        RaiseAll(nameof(Reference), nameof(HasReference), nameof(ShowReference), nameof(ShowTestPattern), nameof(ReferenceInfo));
    }

    public void DeleteReference()
    {
        try { if (File.Exists(ReferenceFile)) File.Delete(ReferenceFile); } catch (Exception ex) { Logger.Warn("Couldn't delete reference: " + ex.Message); }
        ReloadReference();
    }

    public ICommand CaptureReferenceCommand => _captureRef ??= new RelayCommand(() => _main.StartCapture(this));
    public ICommand RemoveReferenceCommand => _removeRef ??= new RelayCommand(() => { DeleteReference(); _main.ShowToast("Reference removed"); });
    public ICommand OpenViewerCommand => _openViewer ??= new RelayCommand(() => _main.OpenViewer(this));
    ICommand? _captureRef, _removeRef, _openViewer;

    /// <summary>Replaces brightness/contrast/gamma for all channels, keeping vibrance and hue.</summary>
    public void ApplyChannels(ChannelValues r, ChannelValues g, ChannelValues b)
    {
        Color.Red = r.Clone(); Color.Green = g.Clone(); Color.Blue = b.Clone();
        Color.Sanitize();
        Channel = 0;
        ColorEdited();
    }

    /// <summary>Marks the current values as saved (used for Revert).</summary>
    public void TakeSnapshot() => _snapshot = Color.Clone();

    // ───────────── activation rules ─────────────
    public ObservableCollection<MatchRule> Rules { get; }
    public bool HasRules => Rules.Count > 0;

    public ActivationMode Activation
    {
        get => Model.Activation;
        set { if (Model.Activation == value) return; Model.Activation = value; RaiseAll(nameof(Activation), nameof(Subtitle)); C.ProfileEdited(Model, structural: true); }
    }

    public MonitorTarget Target
    {
        get => Model.Target;
        set
        {
            if (Model.Target == value) return;
            Model.Target = value;
            if (value == MonitorTarget.Selected && Model.MonitorIds.Count == 0)
            {
                var primary = C.Engine.States.FirstOrDefault(s => s.Display.IsPrimary)?.Display.Id;
                if (primary != null) Model.MonitorIds.Add(primary);
                RebuildMonitors(force: true);
            }
            RaiseAll(nameof(Target), nameof(ShowMonitorPicker), nameof(Subtitle));
            C.ProfileEdited(Model, structural: true);
            if (IsDefault) C.Evaluate(animate: true); // hand monitors over / take them back
        }
    }

    public bool ShowMonitorPicker => !IsDefault && Model.Target == MonitorTarget.Selected;
    /// <summary>Which monitors this profile colors, at the top of the editor (only with 2+ monitors).</summary>
    public bool ShowMonitorRow => IsDefault || C.Engine.States.Count > 1;
    public string MonitorRowTip => IsDefault
        ? "Monitors your Default colors go on. Others are left alone so you can set them yourself (e.g. NVIDIA Control Panel)."
        : "Monitors this game/app colors while it's on. A monitor the Default profile doesn't use gets its own colors back after.";
    string MonitorShort => Model.Target switch
    {
        MonitorTarget.All => "all monitors",
        MonitorTarget.GameMonitor => "its monitor",
        MonitorTarget.Selected => Model.MonitorIds.Count == 1 ? "1 monitor" : $"{Model.MonitorIds.Count} monitors",
        _ => "main monitor",
    };

    IEnumerable<DisplayState> PickableMonitors => C.Engine.States;
    public ObservableCollection<MonitorChoice> Monitors { get; }
    public bool MultipleMonitors => C.Engine.States.Count > 1;

    public void RebuildMonitors(bool force = false)
    {
        var displays = PickableMonitors.Select(s => s.Display).OrderByDescending(d => d.IsPrimary).ThenBy(d => d.DisplayNumber).ToList();
        if (!force && displays.Select(d => (d.Id, d.Label, d.IsPrimary, d.GdiName, d.IsHdr, d.AdapterName)).SequenceEqual(Monitors.Select(m => (m.Id, m.Display.Label, m.Display.IsPrimary, m.Display.GdiName, m.Display.IsHdr, m.Display.AdapterName)))) return;
        Monitors.Clear();
        foreach (var display in displays)
            Monitors.Add(new MonitorChoice(this, display, Model.MonitorIds.Contains(display.Id, StringComparer.OrdinalIgnoreCase)));
        SelectDisplay(Monitors.FirstOrDefault(m => m.Id == _editDisplay)?.Id ?? Monitors.FirstOrDefault()?.Id);
        RaiseAll(nameof(MultipleMonitors), nameof(ShowMonitorRow), nameof(ShowMonitorPicker), nameof(Subtitle));
    }

    internal void MonitorSelectionChanged()
    {
        // Keep ids of monitors that are currently unplugged.
        var connected = Monitors.Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Model.MonitorIds = Model.MonitorIds.Where(id => !connected.Contains(id))
            .Concat(Monitors.Where(m => m.IsSelected).Select(m => m.Id)).ToList();
        RaiseAll(nameof(Subtitle));
        C.ProfileEdited(Model, structural: true);
    }

    public void AddRule(RuleKind kind, string value, string? iconPath = null)
    {
        value = kind == RuleKind.ExeName ? MatchRule.NormalizeExe(value) : MatchRule.NormalizeFolder(value);
        if (kind == RuleKind.Folder && !RuleSafety.IsReasonableFolder(value))
        {
            _main.ShowToast("That folder is too broad. Pick the game's own install folder.");
            return;
        }
        if (Model.Rules.Any(r => r.Kind == kind && string.Equals(r.Value, value, StringComparison.OrdinalIgnoreCase))) return;

        // Warn when another profile already claims this exe.
        var other = C.Settings.Profiles.FirstOrDefault(p => p != Model && p.Rules.Any(r => r.Kind == kind && string.Equals(r.Value, value, StringComparison.OrdinalIgnoreCase)));
        if (other != null) _main.ShowToast($"“{other.Name}” also matches {value}. The profile higher in the list wins.");

        var rule = new MatchRule(kind, value);
        Model.Rules.Add(rule);
        Rules.Add(rule);
        if (Model.IconPath == null && iconPath != null && File.Exists(iconPath))
        {
            Model.IconPath = iconPath;
            RaiseAll(nameof(Icon), nameof(HasIcon));
        }
        RaiseAll(nameof(HasRules), nameof(Subtitle));
        C.ProfileEdited(Model, structural: true);
    }

    void RemoveRule(MatchRule r)
    {
        Model.Rules.Remove(r);
        Rules.Remove(r);
        RaiseAll(nameof(HasRules), nameof(Subtitle));
        C.ProfileEdited(Model, structural: true);
    }

    void BrowseExe()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Programs (*.exe)|*.exe", Title = "Choose the game's .exe" };
        if (dlg.ShowDialog() == true) AddRule(RuleKind.ExeName, dlg.FileName, dlg.FileName);
    }

    void BrowseFolder()
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Choose the game's install folder (any .exe inside it will match)" };
        if (dlg.ShowDialog() == true) AddRule(RuleKind.Folder, dlg.FolderName);
    }

    // ───────────── hotkey ─────────────
    public Hotkey? Hotkey
    {
        get => Model.Hotkey;
        set
        {
            if ((value == null && Model.Hotkey == null) || (value != null && value.SameAs(Model.Hotkey))) return;
            if (value != null)
            {
                var clash = C.Settings.Profiles.FirstOrDefault(p => p != Model && value.SameAs(p.Hotkey));
                if (clash != null || value.SameAs(C.Settings.ToggleAutoHotkey) || value.SameAs(C.Settings.CycleHotkey) || value.SameAs(C.Settings.PanicHotkey) || value.SameAs(C.Settings.CaptureHotkey))
                {
                    _main.ShowToast($"{value} is already used{(clash != null ? $" by “{clash.Name}”" : " by a ChromaSwitch shortcut")}.");
                    Raise();
                    return;
                }
            }
            Model.Hotkey = value;
            Raise();
            C.ProfileEdited(Model, structural: true);
            if (value != null && C.HotkeyConflicts.Any(c => c.Contains(value.ToString())))
                _main.ShowToast($"{value} is taken by another app. Choose a different shortcut.");
        }
    }

    // ───────────── commands ─────────────
    public ICommand RemoveRuleCommand { get; }
    public ICommand AddExeCommand { get; }
    public ICommand AddFolderCommand { get; }
    public ICommand AddRunningCommand { get; }
    public ICommand ApplyTemplateCommand { get; }
    public ICommand ResetColorCommand { get; }
    public ICommand CopyDefaultCommand { get; }
    public ICommand RevertCommand { get; }
    public ICommand ClearHotkeyCommand { get; }

    public IReadOnlyList<ColorTemplate> Templates => ColorTemplate.All;

    public void RefreshAll() => RaiseAll(nameof(Name), nameof(Subtitle), nameof(Icon), nameof(HasIcon), nameof(Initials), nameof(Enabled),
        nameof(Activation), nameof(Target), nameof(ShowMonitorPicker), nameof(Hotkey), nameof(HasRules));
}

public static class RuleSafety
{
    /// <summary>Rejects folders so broad that a folder rule would match unrelated apps.</summary>
    public static bool IsReasonableFolder(string folder)
    {
        try
        {
            var full = Path.GetFullPath(folder).TrimEnd('\\');
            if (full.Length <= 3) return false; // drive root
            var bad = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
            };
            if (bad.Any(b => !string.IsNullOrEmpty(b) && string.Equals(b.TrimEnd('\\'), full, StringComparison.OrdinalIgnoreCase))) return false;
            var name = Path.GetFileName(full);
            if (name.Equals("common", StringComparison.OrdinalIgnoreCase) || name.Equals("steamapps", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Games", StringComparison.OrdinalIgnoreCase) || name.Equals("XboxGames", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Epic Games", StringComparison.OrdinalIgnoreCase) || name.Equals("SteamLibrary", StringComparison.OrdinalIgnoreCase))
                return false;
            if (full.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }
        catch { return false; }
    }
}
