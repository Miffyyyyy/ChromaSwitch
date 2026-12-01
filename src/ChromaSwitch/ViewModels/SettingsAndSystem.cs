using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using ChromaSwitch.Core;
using ChromaSwitch.Services;

namespace ChromaSwitch.ViewModels;

public sealed class SettingsViewModel : ObservableObject
{
    readonly MainViewModel _main;
    AppController C => _main.Controller;
    AppSettings S => C.Settings;

    public SettingsViewModel(MainViewModel main)
    {
        _main = main;
        BackupCommand = new RelayCommand(BackUp);
        RestoreCommand = new RelayCommand(Restore);
        ExportAllCommand = new RelayCommand(ExportAll);
        ImportAllCommand = new RelayCommand(ImportAll);
        OpenDataCommand = new RelayCommand(() => Shell.Open(C.Store.DataDir));
        ResetAppCommand = new RelayCommand(async () => await ResetApp());

        // Reflect a Run entry that another tool or the installer created/removed.
        S.StartWithWindows = StartupManager.IsEnabled();
    }

    void Changed() { C.SettingsChanged(); RaiseAll(nameof(HotkeyConflictText), nameof(HasHotkeyConflicts)); }

    public bool StartWithWindows { get => S.StartWithWindows; set { S.StartWithWindows = value; Changed(); Raise(); } }
    public bool StartMinimized { get => S.StartMinimized; set { S.StartMinimized = value; Changed(); Raise(); } }
    public bool CloseToTray { get => S.CloseToTray; set { S.CloseToTray = value; Changed(); Raise(); } }
    public bool ShowOsd { get => S.ShowOsd; set { S.ShowOsd = value; Changed(); Raise(); } }
    public bool Enforce { get => S.Enforce; set { S.Enforce = value; Changed(); Raise(); } }
    public bool SoftwareSaturation { get => S.SoftwareSaturation; set { S.SoftwareSaturation = value; Changed(); Raise(); _main.RefreshHealth(); } }
    public bool AutoSwitch { get => S.AutoSwitch; set { C.SetAutoSwitch(value); Raise(); } }

    public double TransitionMs
    {
        get => S.TransitionMs;
        set { S.TransitionMs = (int)Math.Round(value / 50) * 50; Changed(); RaiseAll(nameof(TransitionMs), nameof(TransitionText)); }
    }
    public string TransitionText => S.TransitionMs == 0 ? "Instant" : $"{S.TransitionMs} ms";

    public ExitBehavior OnExit { get => S.OnExit; set { S.OnExit = value; Changed(); Raise(); } }

    public Hotkey? ToggleAutoHotkey { get => S.ToggleAutoHotkey; set { if (CheckClash(value, nameof(ToggleAutoHotkey))) { S.ToggleAutoHotkey = value; Changed(); } Raise(); } }
    public Hotkey? CycleHotkey { get => S.CycleHotkey; set { if (CheckClash(value, nameof(CycleHotkey))) { S.CycleHotkey = value; Changed(); } Raise(); } }
    public Hotkey? CaptureHotkey { get => S.CaptureHotkey; set { if (CheckClash(value, nameof(CaptureHotkey))) { S.CaptureHotkey = value; Changed(); } Raise(); } }
    public Hotkey? PanicHotkey { get => S.PanicHotkey; set { if (CheckClash(value, nameof(PanicHotkey))) { S.PanicHotkey = value; Changed(); } Raise(); Raise(nameof(PanicShort)); } }
    public string PanicShort => S.PanicHotkey?.ToString().Replace(" + ", "+") ?? "Not set";

    bool CheckClash(Hotkey? hk, string slot)
    {
        if (hk == null) return true;
        var others = new List<(string, Hotkey?)>
        {
            (nameof(ToggleAutoHotkey), S.ToggleAutoHotkey), (nameof(CycleHotkey), S.CycleHotkey), (nameof(PanicHotkey), S.PanicHotkey),
            (nameof(CaptureHotkey), S.CaptureHotkey),
        };
        if (others.Any(o => o.Item1 != slot && hk.SameAs(o.Item2)) || S.Profiles.Any(p => hk.SameAs(p.Hotkey)))
        {
            _main.ShowToast($"{hk} is already used by another ChromaSwitch shortcut.");
            return false;
        }
        return true;
    }

    public bool HasHotkeyConflicts => C.HotkeyConflicts.Count > 0;
    public string HotkeyConflictText => C.HotkeyConflicts.Count == 0 ? "" :
        "Taken by another app: " + string.Join(", ", C.HotkeyConflicts) + ". Pick a different combination.";

    public string DataDir => C.Store.DataDir;
    public bool IsPortable => C.Store.IsPortable;

    public ICommand ExportAllCommand { get; }
    public ICommand ImportAllCommand { get; }
    public ICommand OpenDataCommand { get; }
    public ICommand ResetAppCommand { get; }

    public void RefreshAll() => RaiseAll(nameof(StartWithWindows), nameof(StartMinimized), nameof(CloseToTray), nameof(ShowOsd), nameof(Enforce),
        nameof(SoftwareSaturation), nameof(AutoSwitch), nameof(TransitionMs), nameof(TransitionText), nameof(OnExit),
        nameof(ToggleAutoHotkey), nameof(CycleHotkey), nameof(PanicHotkey), nameof(CaptureHotkey), nameof(PanicShort), nameof(HasHotkeyConflicts), nameof(HotkeyConflictText));

    sealed class Backup
    {
        public string App { get; set; } = "ChromaSwitch";
        public int Version { get; set; } = 1;
        public List<Profile> Profiles { get; set; } = [];
    }

    public ICommand BackupCommand { get; }
    public ICommand RestoreCommand { get; }
    const string BackupFilter = "ChromaSwitch full backup (*.csbackup)|*.csbackup";

    void BackUp()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = BackupFilter, FileName = $"ChromaSwitch-{DateTime.Now:yyyy-MM-dd}.csbackup" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            SetupBackup.Write(dialog.FileName, C.Store.DataDir, S);
            _main.ShowToast("Full backup saved");
        }
        catch (Exception ex) { _main.ShowToast("Backup failed: " + ex.Message); }
    }

    async void Restore()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = BackupFilter };
        if (dialog.ShowDialog() != true) return;
        if (!await _main.Dialog.Show("Restore this backup?", "ChromaSwitch will close. Open it again to use the restored profiles, settings and screenshots. Your previous data folder will be kept beside the restored one.", "Restore and close", "Cancel")) return;
        try
        {
            SetupBackup.Prepare(dialog.FileName, C.Store.DataDir);
            App.Current.ExitApp();
        }
        catch (Exception ex) { _main.ShowToast("Restore failed: " + ex.Message); }
    }

    void ExportAll()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "ChromaSwitch profiles (*.json)|*.json", FileName = $"ChromaSwitch-profiles-{DateTime.Now:yyyy-MM-dd}.json",
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(new Backup { Profiles = S.Profiles }, SettingsStore.Json));
            _main.ShowToast($"Exported {S.Profiles.Count} profiles");
        }
        catch (Exception ex) { _main.ShowToast("Export failed: " + ex.Message); }
    }

    async void ImportAll()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "ChromaSwitch profiles (*.json)|*.json" };
        if (dlg.ShowDialog() != true) return;
        Backup? backup;
        try
        {
            if (new FileInfo(dlg.FileName).Length > 5_000_000) throw new InvalidDataException("File is too large");
            backup = JsonSerializer.Deserialize<Backup>(File.ReadAllText(dlg.FileName), SettingsStore.Json);
        }
        catch (Exception ex) { _main.ShowToast("Couldn't read that file: " + ex.Message); return; }
        if (backup?.Profiles == null || backup.Profiles.Count == 0) { _main.ShowToast("No profiles found in that file."); return; }

        bool replaceDefault = await _main.Dialog.Show("Import profiles",
            $"Found {backup.Profiles.Count} profiles. Games are added next to your current ones. Replace your Default profile's colors with the imported Default too?",
            "Import & replace Default", "Import games only");
        int added = 0;
        foreach (var p in backup.Profiles)
        {
            p.Sanitize();
            if (p.IsDefault)
            {
                if (replaceDefault)
                {
                    S.Default.Color = p.Color;
                    S.Default.MonitorColors = p.MonitorColors;
                    _main.Profiles[0].RebuildMonitors(force: true);
                    _main.Profiles[0].RefreshAll();
                }
                continue;
            }
            p.Id = Guid.NewGuid();
            p.Hotkey = S.Profiles.Any(x => x.Hotkey != null && x.Hotkey.SameAs(p.Hotkey)) ? null : p.Hotkey;
            S.Profiles.Add(p);
            _main.Profiles.Add(new ProfileViewModel(_main, p));
            added++;
        }
        C.ProfilesChanged();
        _main.ShowToast($"Imported {added} profiles");
    }

    async Task ResetApp()
    {
        if (!await _main.Dialog.Show("Reset ChromaSwitch?", "All profiles and settings will be deleted and colors reset to neutral. A backup copy of your settings is kept in the data folder.", "Reset everything", "Cancel", danger: true)) return;
        try { File.Copy(C.Store.FilePath, Path.Combine(C.Store.DataDir, $"settings.before-reset-{DateTime.Now:yyyyMMdd-HHmmss}.json"), true); } catch { }
        S.Profiles.Clear();
        S.Sanitize();
        _main.Profiles.Clear();
        foreach (var p in S.Profiles) _main.Profiles.Add(new ProfileViewModel(_main, p));
        _main.Selected = _main.Profiles.FirstOrDefault();
        C.ProfilesChanged();
        C.Store.SaveNow();
        _main.ShowToast("ChromaSwitch was reset");
    }
}

public sealed class DisplayRow
{
    public required string Name { get; init; }
    public required string Detail { get; init; }
    public required string Vibrance { get; init; }
    public required string Gamma { get; init; }
    public required string Current { get; init; }
    public bool Hdr { get; init; }
    public bool Primary { get; init; }
}

public sealed class SystemViewModel : ObservableObject
{
    readonly MainViewModel _main;
    AppController C => _main.Controller;

    public ObservableCollection<HealthItem> Checks { get; } = [];
    public ObservableCollection<DisplayRow> Displays { get; } = [];
    public ObservableCollection<string> Gpus { get; } = [];

    public ICommand RefreshCommand { get; }
    public ICommand RunActionCommand { get; }
    public ICommand CopyDiagnosticsCommand { get; }
    public ICommand OpenLogsCommand { get; }
    public ICommand ReapplyCommand { get; }

    public SystemViewModel(MainViewModel main)
    {
        _main = main;
        RefreshCommand = new RelayCommand(() => { C.Engine.RefreshDisplays(); C.Evaluate(animate: false, force: true); Refresh(); _main.ShowToast("Hardware re-detected"); });
        RunActionCommand = new RelayCommand(p => { if (p is HealthItem h) { h.Action?.Invoke(); Refresh(); } });
        CopyDiagnosticsCommand = new RelayCommand(() =>
        {
            try { Clipboard.SetText(Diagnostics.Build(C.Engine, C.Store)); _main.ShowToast("Diagnostics copied. Paste them into your bug report."); }
            catch { _main.ShowToast("Couldn't access the clipboard."); }
        });
        OpenLogsCommand = new RelayCommand(() => { if (Logger.LogDirectory != null) Shell.Open(Logger.LogDirectory); });
        ReapplyCommand = new RelayCommand(() => { C.Engine.ReapplyAll(); _main.ShowToast("Colors re-applied to every monitor"); });
    }

    public void Refresh()
    {
        Checks.Clear();
        foreach (var c in HealthService.Run(C.Engine, _main.EnableSoftwareSaturation, _main.UnlockGamma)) Checks.Add(c);

        Gpus.Clear();
        foreach (var g in DisplayManager.EnumerateGpus()) Gpus.Add($"{g.Name}");

        Displays.Clear();
        foreach (var s in C.Engine.States)
        {
            Displays.Add(new DisplayRow
            {
                Name = $"{s.Display.DisplayNumber}  {s.Display.Label}",
                Detail = $"{s.Display.AdapterName} · {s.Display.Bounds.Width}×{s.Display.Bounds.Height}",
                Vibrance = s.NativeVibrance ? $"{s.Vendor!.VendorName} vibrance" : C.Engine.SoftwareSaturationActive ? "Software saturation" : "No vibrance",
                Gamma = s.Display.IsHdr ? "Gamma off (HDR)" : s.NvcpGamma ? (s.Gamma == GammaResult.Failed ? "NVIDIA color failed" : "NVIDIA color") : s.Gamma switch
                {
                    GammaResult.Applied => "Gamma OK",
                    GammaResult.Limited => $"Gamma limited {s.GammaStrength:P0}",
                    _ => "Gamma failed",
                },
                Current = s.Current.Describe(),
                Hdr = s.Display.IsHdr,
                Primary = s.Display.IsPrimary,
            });
        }
        _main.RefreshHealth();
    }

    public string Version => AppInfo.Version;
}
