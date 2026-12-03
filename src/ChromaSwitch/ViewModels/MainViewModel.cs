using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ChromaSwitch.Core;
using ChromaSwitch.Services;

namespace ChromaSwitch.ViewModels;

public enum Page { Profiles, Settings, System, About }

/// <summary>In-app modal dialog (confirm / text input).</summary>
public sealed class DialogViewModel : ObservableObject
{
    TaskCompletionSource<bool>? _tcs;
    bool _isOpen, _isDanger, _showInput;
    string _title = "", _message = "", _primary = "OK", _secondary = "Cancel", _input = "";

    public bool IsOpen { get => _isOpen; private set => Set(ref _isOpen, value); }
    public string Title { get => _title; private set => Set(ref _title, value); }
    public string Message { get => _message; private set => Set(ref _message, value); }
    public string PrimaryText { get => _primary; private set => Set(ref _primary, value); }
    public string SecondaryText { get => _secondary; private set => Set(ref _secondary, value); }
    public bool IsDanger { get => _isDanger; private set => Set(ref _isDanger, value); }
    public bool ShowInput { get => _showInput; private set => Set(ref _showInput, value); }
    public string Input { get => _input; set => Set(ref _input, value); }

    public ICommand PrimaryCommand { get; }
    public ICommand SecondaryCommand { get; }

    public DialogViewModel()
    {
        PrimaryCommand = new RelayCommand(() => Close(true));
        SecondaryCommand = new RelayCommand(() => Close(false));
    }

    public Task<bool> Show(string title, string message, string primary = "OK", string secondary = "Cancel", bool danger = false, bool input = false, string initial = "")
    {
        _tcs?.TrySetResult(false);
        _tcs = new TaskCompletionSource<bool>();
        Title = title; Message = message; PrimaryText = primary; SecondaryText = secondary; IsDanger = danger; ShowInput = input; Input = initial;
        IsOpen = true;
        return _tcs.Task;
    }

    void Close(bool result)
    {
        IsOpen = false;
        _tcs?.TrySetResult(result);
        _tcs = null;
    }
}

public sealed class MainViewModel : ObservableObject
{
    readonly DispatcherTimer _toastTimer;
    ProfileViewModel? _selected, _editing;
    Page _page = Page.Profiles;
    bool _windowActive, _toastVisible, _showWelcome, _bannerDismissed;
    string _toast = "";
    HealthItem? _banner;

    public AppController Controller { get; }
    public AppSettings Settings => Controller.Settings;
    public ObservableCollection<ProfileViewModel> Profiles { get; } = [];
    public SettingsViewModel SettingsVm { get; }
    public SystemViewModel SystemVm { get; }
    public AddGameViewModel AddGame { get; }
    public DialogViewModel Dialog { get; } = new();

    public MainViewModel(AppController controller)
    {
        Controller = controller;
        foreach (var p in Settings.Profiles) Profiles.Add(new ProfileViewModel(this, p));
        SettingsVm = new SettingsViewModel(this);
        SystemVm = new SystemViewModel(this);
        AddGame = new AddGameViewModel(this);
        _selected = Profiles.FirstOrDefault();

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); ToastVisible = false; };

        controller.StatusChanged += OnStatusChanged;
        controller.ReferenceCaptured += OnReferenceCaptured;
        controller.CaptureArmedChanged += () =>
        {
            if (controller.ArmedCapture == null) _captureFor = null;
            RaiseAll(nameof(CaptureWaiting), nameof(CaptureKeyText));
        };
        controller.Toast += ShowToast;
        controller.Engine.StateChanged += () =>
        {
            foreach (var p in Profiles) p.RebuildMonitors();
            RaiseAll(nameof(VibranceAvailable), nameof(HueAvailable), nameof(VibranceHint), nameof(NvidiaMode), nameof(ColorModeText), nameof(ColorModeTip));
        };

        NavigateCommand = new RelayCommand(p => { if (p is string s && Enum.TryParse<Page>(s, out var pg)) CurrentPage = pg; });
        AddGameCommand = new RelayCommand(() => AddGame.Open(null));
        NewEmptyCommand = new RelayCommand(() => CreateProfile(new Profile { Name = "New profile" }));
        DuplicateCommand = new RelayCommand(p => Duplicate(p as ProfileViewModel ?? Selected), p => (p as ProfileViewModel ?? Selected) != null);
        DeleteCommand = new RelayCommand(async p => await Delete(p as ProfileViewModel ?? Selected), p => (p as ProfileViewModel ?? Selected) is { IsDefault: false });
        MoveUpCommand = new RelayCommand(p => Move(p as ProfileViewModel ?? Selected, -1), p => CanMove(p as ProfileViewModel ?? Selected, -1));
        MoveDownCommand = new RelayCommand(p => Move(p as ProfileViewModel ?? Selected, +1), p => CanMove(p as ProfileViewModel ?? Selected, +1));
        ExportCodeCommand = new RelayCommand(p => ExportCode(p as ProfileViewModel ?? Selected));
        ImportCodeCommand = new RelayCommand(async () => await ImportCode());
        ForceApplyCommand = new RelayCommand(p => TogglePin(p as ProfileViewModel ?? Selected));
        DismissBannerCommand = new RelayCommand(() => { _bannerDismissed = true; Raise(nameof(ShowBanner)); });
        BannerActionCommand = new RelayCommand(() => { _banner?.Action?.Invoke(); RefreshHealth(); });
        OpenSystemCommand = new RelayCommand(() => CurrentPage = Page.System);
        CloseWelcomeCommand = new RelayCommand(() => FinishWelcome(false));
        WelcomeAddGameCommand = new RelayCommand(() => FinishWelcome(true));
        StarCommand = new RelayCommand(() => Shell.Open(AppInfo.RepoUrl));
        AuthorCommand = new RelayCommand(() => Shell.Open(AppInfo.GitHubProfile));
        ReportBugCommand = new RelayCommand(() =>
        {
            try { Clipboard.SetText(Diagnostics.Build(Controller.Engine, Controller.Store)); ShowToast("Diagnostics copied. Paste them into the issue."); } catch { }
            Shell.Open(AppInfo.IssuesUrl);
        });

        ShowWelcome = controller.Store.WasFirstRun;
        RefreshHealth();
        OnStatusChanged();
    }

    // ───────────── navigation / selection ─────────────
    public Page CurrentPage
    {
        get => _page;
        set
        {
            if (!Set(ref _page, value)) return;
            _editing = null;
            if (value == Page.System) SystemVm.Refresh();
            UpdatePreview();
        }
    }

    public ProfileViewModel? Selected
    {
        get => _selected;
        set
        {
            if (value == null && Profiles.Count > 0) return; // keep a selection
            if (ReferenceEquals(_selected, value)) return;
            if (!Set(ref _selected, value)) return;
            _editing = null;
            _selected?.TakeSnapshot();
            Raise(nameof(IsPinned));
            UpdatePreview();
        }
    }

    public void SetWindowActive(bool active)
    {
        _windowActive = active;
        if (!active) _editing = null;
        UpdatePreview();
    }

    public bool LivePreview
    {
        get => Settings.LivePreview;
        set { Settings.LivePreview = value; Controller.Store.Save(); Raise(); UpdatePreview(); }
    }

    void UpdatePreview()
    {
        Controller.SetEditor((_windowActive && _page == Page.Profiles && !AddGame.IsOpen) || _viewer != null ? _selected?.Model : null);
        if (_viewer != null)
        {
            var comparison = new Profile
            {
                Name = "Without profile", Target = MonitorTarget.GameMonitor,
                Color = _viewer.IsDefault ? ColorSettings.Neutral :
                    Settings.Default.ColorFor(_viewer.SelectedDisplayId ?? Controller.Engine.States.FirstOrDefault(s => s.Display.IsPrimary)?.Display.Id ?? ""),
            };
            var look = new Profile { Name = _viewer.Name, Target = MonitorTarget.GameMonitor, Color = _viewer.Color.Clone() };
            Controller.SetPreview(_comparing ? comparison : look);
            return;
        }
        // The switch previews immediately and remains scoped to the visible editor.
        bool preview = _windowActive && _page == Page.Profiles && Settings.LivePreview && _selected != null
                       && !AddGame.IsOpen;
        Controller.SetPreview(preview ? _selected!.Model : null, preview && _selected!.IsDefault ? _selected.SelectedDisplayId : null);
    }

    public void RefreshPreview() => UpdatePreview();

    /// <summary>Called when a profile's colors are edited; starts the live preview for it.</summary>
    public void MarkEditing(ProfileViewModel p)
    {
        if (!ReferenceEquals(p, _selected)) return;
        _editing = p;
        UpdatePreview();
    }

    public bool IsForced => Controller.AppliedMode == SwitchMode.Manual;

    // ───────────── reference capture ─────────────
    ProfileViewModel? _captureFor;
    public bool CaptureWaiting => _captureFor != null;
    public string CaptureKeyText => Settings.CaptureHotkey?.ToString() ?? "the capture shortcut";

    public void StartCapture(ProfileViewModel p)
    {
        if (Settings.CaptureHotkey == null) { ShowToast("Set a capture shortcut in Settings first."); return; }
        _captureFor = p;
        Controller.ArmCapture(p.Model.Id);
        RaiseAll(nameof(CaptureWaiting), nameof(CaptureKeyText));
    }

    public ICommand CancelCaptureCommand => _cancelCapture ??= new RelayCommand(() => Controller.ArmCapture(null));
    ICommand? _cancelCapture;

    void OnReferenceCaptured(Guid id, bool armed)
    {
        var vm = Profiles.FirstOrDefault(p => p.Model.Id == id);
        vm?.ReloadReference();
        if (!armed || vm == null) return;
        CurrentPage = Page.Profiles;
        Selected = vm;
        Controller.ShowWindow();
        ShowToast($"Reference captured for “{vm.Name}”. Click it for a fullscreen preview.");
    }

    // ───────────── fullscreen preview ─────────────
    ProfileViewModel? _viewer;
    bool _comparing;
    static readonly Profile NeutralPreview = new() { Name = "Neutral" };

    /// <summary>Raised to open the fullscreen preview window for a profile.</summary>
    public event Action<ProfileViewModel>? ViewerRequested;

    public void OpenViewer(ProfileViewModel p)
    {
        if (!p.HasReference) { ShowToast("Capture a reference shot first."); return; }
        _viewer = p;
        _comparing = false;
        UpdatePreview();
        ViewerRequested?.Invoke(p);
    }

    public void CloseViewer()
    {
        _viewer = null;
        _comparing = false;
        UpdatePreview();
    }

    /// <summary>While held, the preview shows the screen without this profile (Default, or neutral for Default).</summary>
    public void SetCompare(bool on)
    {
        if (_viewer == null || _comparing == on) return;
        _comparing = on;
        UpdatePreview();
    }

    /// <summary>True when brightness/contrast/gamma go straight through NVIDIA's own controls.</summary>
    public bool NvidiaMode => Controller.Engine.AnyNvcpGamma;
    public string ColorModeText => NvidiaMode ? "NVIDIA Control Panel" : "Windows color mode";
    public string ColorModeTip => NvidiaMode
        ? "All colors are set through the NVIDIA Control Panel's own settings, inside the GPU. No extra layer and no added latency; NVCP shows the same values."
        : "Brightness, contrast and gamma use Windows' per-monitor color curve. Vibrance and hue use your GPU's own controls where available.";
    public ICommand ResumeAutoCommand => _resumeAuto ??= new RelayCommand(() => { Controller.ForceProfile(null); ShowToast("Back to automatic switching"); });
    ICommand? _resumeAuto;

    // ───────────── status ─────────────
    public string StatusText => Controller.StatusText;

    public Brush StatusBrush => (Brush)Application.Current.FindResource(Controller.Mode switch
    {
        SwitchMode.Auto => "GoodBrush",
        SwitchMode.Preview => "AccentBrush",
        SwitchMode.Manual => "WarnBrush",
        SwitchMode.Paused => "WarnBrush",
        _ => "BadBrush",
    });

    public bool AutoSwitch
    {
        get => Settings.AutoSwitch;
        set => Controller.SetAutoSwitch(value);
    }

    public bool IsPinned => _selected != null && Controller.ManualOverride == _selected.Model.Id;

    public bool VibranceAvailable => Controller.Engine.VibranceAvailable;
    public bool HueAvailable => Controller.Engine.States.Any(s => s.NativeHue) || Controller.Engine.SoftwareSaturationActive;
    public string VibranceHint => Controller.Engine.States.Any(s => s.Vendor is Core.Vendors.AmdColor) ? "Saturation (AMD)" : "Digital vibrance";

    void OnStatusChanged()
    {
        var appliedId = Controller.AppliedProfile.Id;
        foreach (var p in Profiles) p.IsActive = p.Model.Id == appliedId;
        RaiseAll(nameof(StatusText), nameof(StatusBrush), nameof(AutoSwitch), nameof(IsPinned), nameof(IsForced), nameof(VibranceAvailable), nameof(HueAvailable), nameof(VibranceHint));
    }

    // ───────────── toast ─────────────
    public string ToastText { get => _toast; private set => Set(ref _toast, value); }
    public bool ToastVisible { get => _toastVisible; private set => Set(ref _toastVisible, value); }

    public void ShowToast(string text)
    {
        ToastText = text;
        ToastVisible = true;
        _toastTimer.Stop();
        _toastTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(text.Length / 18.0, 3, 8));
        _toastTimer.Start();
    }

    // ───────────── health banner / welcome ─────────────
    public HealthItem? Banner { get => _banner; private set { Set(ref _banner, value); Raise(nameof(ShowBanner)); } }
    public bool ShowBanner => _banner != null && !_bannerDismissed;
    public List<HealthItem> WelcomeChecks { get; private set; } = [];

    public void RefreshHealth()
    {
        var items = HealthService.Run(Controller.Engine, EnableSoftwareSaturation, UnlockGamma, () => _ = ImportNvcp(null));
        WelcomeChecks = items;
        Raise(nameof(WelcomeChecks));
        Banner = items.Where(i => i.Level >= HealthLevel.Warning).OrderByDescending(i => i.Level).FirstOrDefault();
    }

    public void EnableSoftwareSaturation()
    {
        Settings.SoftwareSaturation = true;
        Controller.SettingsChanged();
        SettingsVm.RefreshAll();
        ShowToast("Software saturation enabled");
        RefreshHealth();
        SystemVm.Refresh();
    }

    public void UnlockGamma()
    {
        if (Controller.UnlockGammaRange()) ShowToast("Full gamma range unlocked. If values still look softened, sign out and back in.");
        else ShowToast("Gamma range was not changed (the admin prompt was cancelled or blocked).");
        RefreshHealth();
        SystemVm.Refresh();
    }

    public bool ShowWelcome { get => _showWelcome; set => Set(ref _showWelcome, value); }

    // In NVIDIA mode ChromaSwitch writes NVCP's values itself, so importing them would only read our own.
    public bool CanImportNvcp => Controller.Engine.Nvidia.Available && !Controller.Engine.AnyNvcpGamma && NvcpImport.ReadAll().Count > 0;

    /// <summary>Copies NVCP's brightness/contrast/gamma into a profile (Default when null).</summary>
    public async Task ImportNvcp(ProfileViewModel? target)
    {
        target ??= Profiles.FirstOrDefault(p => p.IsDefault);
        if (target == null) return;
        var e = NvcpImport.Best();
        if (e == null) { ShowToast("No NVIDIA Control Panel color settings found."); return; }
        if (e.IsNeutral) { ShowToast("NVIDIA Control Panel's color sliders are at defaults. Nothing to import."); return; }

        target.ApplyChannels(e.Red, e.Green, e.Blue);
        if (ShowWelcome) FinishWelcome(false);
        CurrentPage = Page.Profiles;
        Selected = target;
        Logger.Info($"Imported NVCP color from device {e.DeviceId} into '{target.Name}': {e.Describe()}");

        if (await Dialog.Show("Imported from NVIDIA Control Panel",
                $"{e.Describe()} is now in “{target.Name}”.\n\nLast step: in NVCP, open 'Adjust desktop color settings' and click Restore Defaults, so the two don't stack.",
                "Open NVIDIA Control Panel", "Later"))
            HealthService.OpenNvcp();
        RefreshHealth();
    }

    void FinishWelcome(bool addGame)
    {
        ShowWelcome = false;
        Settings.FirstRunCompleted = true;
        Controller.Store.Save();
        if (addGame) AddGame.Open(null);
    }

    // ───────────── profile management ─────────────
    public ICommand NavigateCommand { get; }
    public ICommand AddGameCommand { get; }
    public ICommand NewEmptyCommand { get; }
    public ICommand DuplicateCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand MoveUpCommand { get; }
    public ICommand MoveDownCommand { get; }
    public ICommand ExportCodeCommand { get; }
    public ICommand ImportCodeCommand { get; }
    public ICommand ForceApplyCommand { get; }
    public ICommand DismissBannerCommand { get; }
    public ICommand BannerActionCommand { get; }
    public ICommand OpenSystemCommand { get; }
    public ICommand CloseWelcomeCommand { get; }
    public ICommand WelcomeAddGameCommand { get; }
    public ICommand StarCommand { get; }
    public ICommand AuthorCommand { get; }
    public ICommand ReportBugCommand { get; }

    public ProfileViewModel CreateProfile(Profile p)
    {
        p.Sanitize();
        Settings.Profiles.Add(p);
        var vm = new ProfileViewModel(this, p);
        Profiles.Add(vm);
        Controller.ProfilesChanged();
        CurrentPage = Page.Profiles;
        Selected = vm;
        return vm;
    }

    public ProfileViewModel? FindByExe(string exe)
    {
        exe = MatchRule.NormalizeExe(exe);
        return Profiles.FirstOrDefault(p => p.Model.Rules.Any(r => r.Kind == RuleKind.ExeName && string.Equals(r.Value, exe, StringComparison.OrdinalIgnoreCase)));
    }

    void Duplicate(ProfileViewModel? src)
    {
        if (src == null) return;
        var copy = src.Model.Clone(newId: true);
        copy.IsDefault = false;
        copy.Name = src.Model.Name + " (copy)";
        copy.Hotkey = null;
        if (src.IsDefault) copy.Rules.Clear();
        CreateProfile(copy);
        ShowToast($"Duplicated “{src.Name}”");
    }

    async Task Delete(ProfileViewModel? p)
    {
        if (p == null || p.IsDefault) return;
        if (!await Dialog.Show("Delete profile?", $"“{p.Name}” and its color settings will be removed. This can't be undone.", "Delete", "Cancel", danger: true)) return;
        int idx = Profiles.IndexOf(p);
        Settings.Profiles.Remove(p.Model);
        Profiles.Remove(p);
        p.DeleteReference();
        Selected = Profiles.ElementAtOrDefault(Math.Max(0, idx - 1)) ?? Profiles.FirstOrDefault();
        Controller.ProfilesChanged();
        ShowToast($"Deleted “{p.Name}”");
    }

    bool CanMove(ProfileViewModel? p, int dir)
    {
        if (p == null || p.IsDefault) return false;
        int i = Profiles.IndexOf(p) + dir;
        return i >= 1 && i < Profiles.Count;
    }

    void Move(ProfileViewModel? p, int dir)
    {
        if (!CanMove(p, dir)) return;
        int i = Profiles.IndexOf(p!);
        Profiles.Move(i, i + dir);
        Settings.Profiles.Remove(p!.Model);
        Settings.Profiles.Insert(i + dir, p.Model);
        Controller.ProfilesChanged();
        Selected = p;
    }

    void ExportCode(ProfileViewModel? p)
    {
        if (p == null) return;
        try
        {
            Clipboard.SetText(ShareCodes.Encode(p.Model));
            ShowToast($"Share code for “{p.Name}” copied. Paste it anywhere; friends can import it with Import code.");
        }
        catch { ShowToast("Couldn't access the clipboard. Try again."); }
    }

    async Task ImportCode()
    {
        string initial = "";
        try { if (Clipboard.ContainsText() && Clipboard.GetText().TrimStart().StartsWith("CS1:", StringComparison.OrdinalIgnoreCase)) initial = Clipboard.GetText().Trim(); } catch { }
        if (!await Dialog.Show("Import a profile", "Paste a ChromaSwitch share code (starts with CS1:).", "Import", "Cancel", input: true, initial: initial)) return;
        var profile = ShareCodes.Decode(Dialog.Input);
        if (profile == null)
        {
            ShowToast("That doesn't look like a valid share code.");
            return;
        }
        CreateProfile(profile);
        ShowToast($"Imported “{profile.Name}”");
    }

    void TogglePin(ProfileViewModel? p)
    {
        if (p == null) return;
        if (Controller.ManualOverride == p.Model.Id)
        {
            Controller.ForceProfile(null);
            ShowToast("Back to automatic switching");
        }
        else
        {
            Controller.ForceProfile(p.Model.Id);
            ShowToast($"“{p.Name}” pinned. It stays applied until you unpin it or pick Automatic in the tray.");
        }
        Raise(nameof(IsPinned));
    }
}
