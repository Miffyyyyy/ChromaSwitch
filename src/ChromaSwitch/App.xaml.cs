using System.Windows;
using System.Windows.Threading;
using ChromaSwitch.Services;
using ChromaSwitch.UI;
using ChromaSwitch.ViewModels;

namespace ChromaSwitch;

public partial class App : Application
{
    SingleInstance? _single;
    AppController? _controller;
    MainViewModel? _vm;
    MainWindow? _window;
    OsdWindow? _osd;

    public bool IsExiting { get; private set; }
    public static new App Current => (App)Application.Current;
    public AppController Controller => _controller!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _single = new SingleInstance(() => Dispatcher.BeginInvoke(ShowMain));
        if (!_single.IsFirst)
        {
            Shutdown();
            return;
        }

        var store = new SettingsStore(Dispatcher);
        bool restored;
        try { restored = SetupBackup.Activate(store.DataDir); }
        catch (Exception ex)
        {
            MessageBox.Show($"Couldn't activate the restored backup. {ex.Message}", "ChromaSwitch");
            Shutdown(1);
            return;
        }
        Logger.Initialize(store.DataDir);
        Logger.Info($"=== ChromaSwitch {AppInfo.Version} starting ({Environment.OSVersion.VersionString}) args=[{string.Join(" ", e.Args)}] ===");

        DispatcherUnhandledException += OnDispatcherException;
        AppDomain.CurrentDomain.UnhandledException += OnFatalException;
        TaskScheduler.UnobservedTaskException += (_, ex) => { Logger.Error("Unobserved task exception", ex.Exception); ex.SetObserved(); };

        store.Load();
        AppTheme.Apply(store.Settings.LightTheme);
        if (restored) StartupManager.Set(store.Settings.StartWithWindows);

        try
        {
            _controller = new AppController(Dispatcher, store);
        }
        catch (Exception ex)
        {
            Logger.Error("Startup failed", ex);
            MessageBox.Show($"ChromaSwitch couldn't start:\n\n{ex.Message}\n\nLogs: {Logger.LogDirectory}", "ChromaSwitch", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        _controller.ShowWindowRequested += ShowMain;
        _controller.ExitRequested += ExitApp;
        _controller.OsdRequested += (title, sub, gdi) =>
        {
            _osd ??= new OsdWindow();
            _osd.ShowMessage(title, sub, gdi);
        };
        _controller.AttachTray(LoadTrayIcon());
        HotkeyBox.RecordingChanged += recording => _controller.SuspendHotkeys(recording);

        _vm = new MainViewModel(_controller);
        _vm.ViewerRequested += profile =>
        {
            var viewer = new ReferenceViewer(_vm, profile);
            if (_window != null)
            {
                // Open on the same monitor as the main window; it maximizes itself there.
                viewer.Left = _window.Left + 40;
                viewer.Top = _window.Top + 40;
                viewer.Width = 800;
                viewer.Height = 600;
            }
            viewer.Show();
        };
        SessionEnding += (_, _) => { Logger.Info("Windows session ending"); _controller?.Shutdown(); };

        bool launchedToTray = e.Args.Any(a => a.Equals("--tray", StringComparison.OrdinalIgnoreCase) || a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        if (!(launchedToTray && store.Settings.StartMinimized && !store.WasFirstRun))
            ShowMain();
        else
        {
            // Started hidden: once startup work (driver libraries, first apply) settles, give memory back.
            var trim = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            trim.Tick += (_, _) => { trim.Stop(); if (_window == null) TrimMemory(); };
            trim.Start();
        }
    }

    static System.Drawing.Icon LoadTrayIcon()
    {
        try
        {
            var info = GetResourceStream(new Uri("pack://application:,,,/Assets/ChromaSwitch.ico"));
            if (info != null)
            {
                using var s = info.Stream;
                return new System.Drawing.Icon(s, System.Windows.Forms.SystemInformation.SmallIconSize);
            }
        }
        catch (Exception ex) { Logger.Error("Tray icon load failed", ex); }
        return System.Drawing.SystemIcons.Application;
    }

    public void ShowMain()
    {
        if (IsExiting || _vm == null) return;
        if (_window == null)
        {
            _window = new MainWindow(_vm);
            _window.Closed += (_, _) => _window = null;
        }
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
        _window.Topmost = true;  // reliably bring to front when restored from the tray
        _window.Topmost = false;
        _window.Focus();
    }

    public bool ClosingForTray { get; private set; }

    public void HideToTray()
    {
        // Destroy the window instead of hiding it: WPF visuals are the bulk of the memory, and
        // a tray app should be light while you game. It is rebuilt in a moment when reopened.
        var w = _window;
        _window = null;
        ClosingForTray = true;
        try { w?.Close(); } finally { ClosingForTray = false; }
        Dispatcher.BeginInvoke(TrimMemory, DispatcherPriority.ApplicationIdle);
        var s = _controller!.Settings;
        if (!s.TrayHintShown)
        {
            s.TrayHintShown = true;
            _controller.Store.Save();
            _controller.ShowTrayBalloon("ChromaSwitch is still running", "It keeps switching colors for your games from the tray. Right-click the icon to exit.");
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);

    static void TrimMemory()
    {
        try
        {
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect();
            SetProcessWorkingSetSize(System.Diagnostics.Process.GetCurrentProcess().Handle, -1, -1);
        }
        catch { }
    }

    public void ExitApp()
    {
        if (IsExiting) return;
        IsExiting = true;
        Logger.Info("Exiting");
        try { _window?.Close(); } catch { }
        try { _osd?.Close(); } catch { }
        _controller?.Shutdown();
        _single?.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _controller?.Shutdown();
        base.OnExit(e);
    }

    void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Logger.Error("Unhandled UI exception", e.Exception);
        e.Handled = true;
        _vm?.ShowToast("Something went wrong: " + e.Exception.Message + " (details are in the log)");
    }

    void OnFatalException(object sender, UnhandledExceptionEventArgs e)
    {
        Logger.Error("Fatal exception", e.ExceptionObject as Exception);
        // Never leave the screen stuck in a weird color state.
        try
        {
            if (_controller != null)
            {
                var s = _controller.Settings;
                _controller.Engine.EmergencyRestore(d => s.OnExit == Core.ExitBehavior.ResetNeutral ? Core.ColorSettings.Neutral : s.Default.ColorFor(d.Id), _controller.BorrowedLooks);
                _controller.Store.SaveNow();
            }
        }
        catch { }
    }
}
