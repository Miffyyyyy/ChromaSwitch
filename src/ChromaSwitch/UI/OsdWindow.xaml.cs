using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ChromaSwitch.Interop;

namespace ChromaSwitch.UI;

/// <summary>Small click-through toast shown on the game's monitor when the profile changes.</summary>
public partial class OsdWindow : Window
{
    readonly DispatcherTimer _hide;
    IntPtr _hwnd;

    public OsdWindow()
    {
        InitializeComponent();
        _hide = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1900) };
        _hide.Tick += (_, _) => { _hide.Stop(); FadeOut(); };
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
            ex |= Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_LAYERED;
            Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, new IntPtr(ex));
        };
    }

    public void ShowMessage(string title, string sub, string? gdiName)
    {
        TitleText.Text = title;
        SubText.Text = sub;
        if (!IsVisible) Show();
        UpdateLayout();
        Position(gdiName);

        BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)));
        Slide.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty,
            new DoubleAnimation(-10, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        _hide.Stop();
        _hide.Start();
    }

    void Position(string? gdiName)
    {
        if (_hwnd == IntPtr.Zero) return;
        var screen = System.Windows.Forms.Screen.AllScreens.FirstOrDefault(s => string.Equals(s.DeviceName, gdiName, StringComparison.OrdinalIgnoreCase))
                     ?? System.Windows.Forms.Screen.PrimaryScreen;
        if (screen == null) return;
        var area = screen.WorkingArea;
        // Move onto the monitor first so WPF picks up that monitor's DPI, then measure in pixels.
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, area.Left + 40, area.Top + 40, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        UpdateLayout();
        Native.GetWindowRect(_hwnd, out var r);
        int x = area.Left + (area.Width - r.Width) / 2;
        int y = area.Top + Math.Max(12, area.Height / 18);
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
    }

    void FadeOut()
    {
        var a = new DoubleAnimation(0, TimeSpan.FromMilliseconds(260));
        a.Completed += (_, _) => { if (!_hide.IsEnabled) Hide(); };
        BeginAnimation(OpacityProperty, a);
    }
}
