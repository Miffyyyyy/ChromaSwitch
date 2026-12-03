using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using ChromaSwitch.Interop;
using ChromaSwitch.Services;
using ChromaSwitch.ViewModels;

namespace ChromaSwitch.UI;

public partial class MainWindow : Window
{
    readonly MainViewModel _vm;

    public MainWindow(MainViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
        ThemeButton.Content = vm.Settings.LightTheme ? "\uE708" : "\uE706";

        var s = vm.Settings;
        if (s.WindowWidth >= MinWidth && s.WindowHeight >= MinHeight
            && s.WindowWidth <= SystemParameters.VirtualScreenWidth && s.WindowHeight <= SystemParameters.VirtualScreenHeight)
        {
            Width = s.WindowWidth;
            Height = s.WindowHeight;
        }

        Activated += (_, _) => _vm.SetWindowActive(true);
        Deactivated += (_, _) => _vm.SetWindowActive(false);
        IsVisibleChanged += (_, _) => { if (!IsVisible) _vm.SetWindowActive(false); };
        StateChanged += (_, _) => UpdateMaximized();
        SourceInitialized += (_, _) => ApplyDwmStyle();
        vm.PropertyChanged += OnVmChanged;
        vm.Dialog.PropertyChanged += OnDialogChanged;
        Closed += (_, _) =>
        {
            // The view-model outlives this window; drop our handlers so the window can be collected.
            vm.PropertyChanged -= OnVmChanged;
            vm.Dialog.PropertyChanged -= OnDialogChanged;
            _vm.SetWindowActive(false);
            DataContext = null;
        };
    }

    void Theme_Click(object sender, RoutedEventArgs e)
    {
        _vm.Settings.LightTheme = !_vm.Settings.LightTheme;
        AppTheme.Apply(_vm.Settings.LightTheme);
        ThemeButton.Content = _vm.Settings.LightTheme ? "\uE708" : "\uE706";
        _vm.Controller.Store.Save();
        ApplyDwmStyle();
    }

    void OnDialogChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DialogViewModel.IsOpen) && _vm.Dialog.IsOpen && _vm.Dialog.ShowInput)
            Dispatcher.BeginInvoke(() => { DialogInput.Focus(); DialogInput.SelectAll(); }, System.Windows.Threading.DispatcherPriority.Input);
    }

    void ApplyDwmStyle()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        int dark = _vm.Settings.LightTheme ? 0 : 1, round = 2, border = 0x00362D24; // COLORREF (BGR) for #242D36
        Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int)); // Windows 11 only; ignored on 10
        Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_BORDER_COLOR, ref border, sizeof(int));
    }

    void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.ToastVisible))
        {
            Toast.BeginAnimation(OpacityProperty, new DoubleAnimation(_vm.ToastVisible ? 1 : 0, TimeSpan.FromMilliseconds(_vm.ToastVisible ? 180 : 300)));
        }
    }

    void UpdateMaximized()
    {
        // A chrome-less maximized window overhangs the screen by the resize border; pad it back in.
        Root.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        MaxButton.Content = WindowState == WindowState.Maximized ? "" : "";
        MaxButton.ToolTip = WindowState == WindowState.Maximized ? "Restore" : "Maximize";
    }

    void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Maximize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void HealthAction_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is HealthItem h)
        {
            h.Action?.Invoke();
            _vm.RefreshHealth();
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (WindowState == WindowState.Normal)
        {
            _vm.Settings.WindowWidth = ActualWidth;
            _vm.Settings.WindowHeight = ActualHeight;
            _vm.Controller.Store.Save();
        }

        var app = App.Current;
        if (!app.IsExiting && !app.ClosingForTray)
        {
            e.Cancel = true;
            // Never close/hide from inside Closing; WPF forbids it. Defer to the next dispatcher turn.
            if (_vm.Settings.CloseToTray) Dispatcher.BeginInvoke(app.HideToTray);
            else Dispatcher.BeginInvoke(app.ExitApp);
            return;
        }
        base.OnClosing(e);
    }
}
