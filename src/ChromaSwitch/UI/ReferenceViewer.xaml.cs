using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ChromaSwitch.ViewModels;

namespace ChromaSwitch.UI;

/// <summary>
/// Fullscreen reference preview: the captured game/app frame fills the screen while the profile's
/// real colors are applied by the GPU, so what you see is exactly what you'll get in game.
/// </summary>
public partial class ReferenceViewer : Window
{
    readonly MainViewModel _main;
    readonly ProfileViewModel _profile;
    readonly DispatcherTimer _hintTimer;
    bool _closing, _wasActive;

    public ReferenceViewer(MainViewModel main, ProfileViewModel profile)
    {
        _main = main;
        _profile = profile;
        DataContext = profile;
        InitializeComponent();
        Shot.Source = profile.LoadFullReference();
        CompareText.Text = profile.IsDefault ? "Neutral colors (without Default)" : "Without this profile (your Default colors)";

        _hintTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _hintTimer.Tick += (_, _) => { _hintTimer.Stop(); Hint.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(400))); };
        Loaded += (_, _) =>
        {
            WindowState = WindowState.Maximized;
            Activate();
            Interop.Native.SetForegroundWindow(new System.Windows.Interop.WindowInteropHelper(this).Handle);
            Focus();
            _hintTimer.Start();
        };
        // Leaving the preview (alt-tab, click elsewhere) ends it, so the screen never stays in preview.
        // Only once it has really had focus: Windows may not hand focus over instantly on open.
        Activated += (_, _) => _wasActive = true;
        Deactivated += (_, _) => { if (_wasActive) SafeClose(); };
        Closed += (_, _) => _main.CloseViewer();
        MouseMove += (_, _) => ShowHint();
    }

    void ShowHint()
    {
        Hint.BeginAnimation(OpacityProperty, null);
        Hint.Opacity = 1;
        _hintTimer.Stop();
        _hintTimer.Start();
    }

    void SafeClose()
    {
        if (_closing) return;
        _closing = true;
        Dispatcher.BeginInvoke(Close);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                e.Handled = true;
                SafeClose();
                return;
            case Key.Space:
                e.Handled = true;
                if (!e.IsRepeat) { _main.SetCompare(true); CompareBadge.Visibility = Visibility.Visible; }
                return;
            case Key.Tab:
                e.Handled = true;
                Panel.Visibility = Panel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
                return;
        }
        base.OnPreviewKeyDown(e);
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        if (e.Key == Key.Space)
        {
            e.Handled = true;
            _main.SetCompare(false);
            CompareBadge.Visibility = Visibility.Collapsed;
            return;
        }
        base.OnPreviewKeyUp(e);
    }
}
