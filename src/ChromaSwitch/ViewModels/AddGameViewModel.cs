using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using ChromaSwitch.Core;
using ChromaSwitch.Detection;
using ChromaSwitch.Services;

namespace ChromaSwitch.ViewModels;

public sealed class PickItem : ObservableObject
{
    ImageSource? _icon;
    string? _exePath;
    string _subtitle = "";

    public required string Title { get; init; }
    public string? ExeName { get; set; }
    public string? InstallDir { get; init; }
    public required string Source { get; init; }
    public bool Fullscreen { get; init; }
    public bool AlreadyAdded { get; set; }

    public string? ExePath { get => _exePath; set { Set(ref _exePath, value); Icon = IconCache.Get(value); } }
    public ImageSource? Icon { get => _icon; set { Set(ref _icon, value); Raise(nameof(HasIcon)); } }
    public bool HasIcon => _icon != null;
    public string Subtitle { get => _subtitle; set => Set(ref _subtitle, value); }
    public string Initial => Title.Length > 0 ? Title[..1].ToUpperInvariant() : "?";
}

/// <summary>"Add a game" picker: running apps, installed libraries, recently played, or browse.</summary>
public sealed class AddGameViewModel : ObservableObject
{
    readonly MainViewModel _main;
    ProfileViewModel? _target;
    bool _isOpen, _isScanning, _scanned;
    string _search = "", _tab = "Running";

    public ObservableCollection<PickItem> RunningItems { get; } = [];
    public ObservableCollection<PickItem> InstalledItems { get; } = [];
    public ObservableCollection<PickItem> RecentItems { get; } = [];
    public ICollectionView RunningView { get; }
    public ICollectionView InstalledView { get; }

    public ICommand PickCommand { get; }
    public ICommand BrowseCommand { get; }
    public ICommand CloseCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand TabCommand { get; }

    public AddGameViewModel(MainViewModel main)
    {
        _main = main;
        RunningView = CollectionViewSource.GetDefaultView(RunningItems);
        RunningView.Filter = Filter;
        InstalledView = CollectionViewSource.GetDefaultView(InstalledItems);
        InstalledView.Filter = Filter;

        PickCommand = new RelayCommand(p => { if (p is PickItem i) Pick(i); });
        BrowseCommand = new RelayCommand(Browse);
        CloseCommand = new RelayCommand(Close);
        RefreshCommand = new RelayCommand(() => { LoadRunning(); _ = ScanInstalled(force: true); });
        TabCommand = new RelayCommand(p => { if (p is string s) Tab = s; });
    }

    public bool IsOpen { get => _isOpen; private set { Set(ref _isOpen, value); _main.RefreshPreview(); } }
    public bool IsScanning { get => _isScanning; private set => Set(ref _isScanning, value); }
    public string Title => _target == null ? "Add a game or app" : $"Add an app to “{_target.Name}”";
    public string Subtitle => _target == null
        ? "Pick what you play."
        : "Pick the app that should trigger this profile.";

    public string Tab
    {
        get => _tab;
        set { if (Set(ref _tab, value)) RaiseAll(nameof(IsRunningTab), nameof(IsInstalledTab)); }
    }
    public bool IsRunningTab { get => _tab == "Running"; set { if (value) Tab = "Running"; } }
    public bool IsInstalledTab { get => _tab == "Installed"; set { if (value) Tab = "Installed"; } }
    public bool HasRecent => RecentItems.Count > 0;

    public string Search
    {
        get => _search;
        set { if (Set(ref _search, value)) { RunningView.Refresh(); InstalledView.Refresh(); } }
    }

    bool Filter(object o)
    {
        if (string.IsNullOrWhiteSpace(_search) || o is not PickItem i) return true;
        return i.Title.Contains(_search, StringComparison.CurrentCultureIgnoreCase)
            || (i.ExeName?.Contains(_search, StringComparison.OrdinalIgnoreCase) ?? false)
            || i.Source.Contains(_search, StringComparison.OrdinalIgnoreCase);
    }

    public void Open(ProfileViewModel? target)
    {
        _target = target;
        Search = "";
        RaiseAll(nameof(Title), nameof(Subtitle));
        LoadRunning();
        LoadRecent();
        Tab = RunningItems.Any(r => r.Fullscreen) || target != null ? "Running" : (_scanned && InstalledItems.Count > 0 ? "Installed" : "Running");
        IsOpen = true;
        _ = ScanInstalled(force: false);
    }

    void Close() => IsOpen = false;

    void LoadRunning()
    {
        RunningItems.Clear();
        foreach (var app in RunningApps.List())
        {
            RunningItems.Add(new PickItem
            {
                Title = string.IsNullOrWhiteSpace(app.Title) ? Path.GetFileNameWithoutExtension(app.ExeName) : app.Title,
                ExeName = app.ExeName,
                ExePath = app.Path,
                Source = app.Fullscreen ? "Fullscreen" : "Running",
                Fullscreen = app.Fullscreen,
                Subtitle = app.ExeName,
                AlreadyAdded = _main.FindByExe(app.ExeName) != null,
            });
        }
    }

    void LoadRecent()
    {
        RecentItems.Clear();
        foreach (var app in _main.Controller.RecentUnmatched)
        {
            if (_main.FindByExe(app.ExeName) != null) continue;
            RecentItems.Add(new PickItem
            {
                Title = string.IsNullOrWhiteSpace(app.Title) ? Path.GetFileNameWithoutExtension(app.ExeName) : app.Title,
                ExeName = app.ExeName, ExePath = app.Path, Source = "Recently played", Subtitle = app.ExeName,
            });
        }
        Raise(nameof(HasRecent));
    }

    async Task ScanInstalled(bool force)
    {
        if (IsScanning || (_scanned && !force)) return;
        IsScanning = true;
        try
        {
            var games = await Task.Run(GameLibraryScanner.Scan);
            InstalledItems.Clear();
            var items = games.Select(g => new PickItem
            {
                Title = g.Name, InstallDir = g.InstallDir, Source = g.Source, ExePath = g.ExePath,
                ExeName = g.ExePath != null ? Path.GetFileName(g.ExePath) : null, Subtitle = g.InstallDir,
            }).ToList();
            foreach (var i in items) InstalledItems.Add(i);
            _scanned = true;

            // Find each game's real exe in the background (for icons and exact matching).
            foreach (var i in items.Where(i => i.ExePath == null))
            {
                var exe = await Task.Run(() => GameLibraryScanner.GuessMainExe(i.InstallDir!, i.Title));
                if (exe == null) continue;
                i.ExePath = exe;
                i.ExeName = Path.GetFileName(exe);
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Installed game scan failed", ex);
        }
        finally { IsScanning = false; }
    }

    void Browse()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Programs (*.exe)|*.exe", Title = "Choose the game's .exe" };
        if (dlg.ShowDialog() != true) return;
        Pick(new PickItem
        {
            Title = FriendlyName(dlg.FileName, null), ExeName = Path.GetFileName(dlg.FileName), ExePath = dlg.FileName, Source = "Browse",
        });
    }

    void Pick(PickItem item)
    {
        if (_target != null)
        {
            if (item.ExeName != null) _target.AddRule(RuleKind.ExeName, item.ExeName, item.ExePath);
            else if (item.InstallDir != null) _target.AddRule(RuleKind.Folder, item.InstallDir);
            IsOpen = false;
            return;
        }

        if (item.ExeName != null && _main.FindByExe(item.ExeName) is { } existing)
        {
            IsOpen = false;
            _main.Selected = existing;
            _main.ShowToast($"{item.ExeName} already has a profile: “{existing.Name}”.");
            return;
        }

        var profile = new Profile
        {
            Name = item.InstallDir != null ? item.Title : FriendlyName(item.ExePath, item.Title),
            IconPath = item.ExePath,
            Source = item.Source is "Running" or "Fullscreen" or "Browse" or "Recently played" ? null : item.Source,
            Color = _main.Controller.MainDesktopColor.Clone(),
        };
        if (item.InstallDir != null && RuleSafety.IsReasonableFolder(item.InstallDir)) profile.Rules.Add(new MatchRule(RuleKind.Folder, MatchRule.NormalizeFolder(item.InstallDir)));
        if (item.ExeName != null) profile.Rules.Add(new MatchRule(RuleKind.ExeName, MatchRule.NormalizeExe(item.ExeName)));
        if (profile.Rules.Count == 0)
        {
            _main.ShowToast("Couldn't find an executable for that game. Use Browse to pick its .exe.");
            return;
        }
        IsOpen = false;
        _main.CreateProfile(profile);
        _main.ShowToast($"“{profile.Name}” added. Tune its colors and they'll apply whenever it's in focus.");
    }

    /// <summary>Best human name for an exe: window title, then product name, then file name.</summary>
    static string FriendlyName(string? path, string? title)
    {
        static bool Generic(string? s) => string.IsNullOrWhiteSpace(s) || s.Length > 48
            || s.Contains("Bootstrap", StringComparison.OrdinalIgnoreCase) || s.Contains("Unreal", StringComparison.OrdinalIgnoreCase)
            || s.Equals("Game", StringComparison.OrdinalIgnoreCase);
        if (!Generic(title)) return title!.Trim();
        if (path != null && File.Exists(path))
        {
            try
            {
                var fvi = FileVersionInfo.GetVersionInfo(path);
                if (!Generic(fvi.ProductName)) return fvi.ProductName!.Trim();
                if (!Generic(fvi.FileDescription)) return fvi.FileDescription!.Trim();
            }
            catch { }
            var name = Path.GetFileNameWithoutExtension(path).Replace("-Win64-Shipping", "", StringComparison.OrdinalIgnoreCase);
            return name;
        }
        return string.IsNullOrWhiteSpace(title) ? "New game" : title.Trim();
    }
}
