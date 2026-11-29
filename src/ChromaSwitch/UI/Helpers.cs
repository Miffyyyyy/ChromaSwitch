using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using ChromaSwitch.Core;
using ChromaSwitch.Services;

namespace ChromaSwitch.UI;

// ═════════════════════ Converters ═════════════════════

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c)
    {
        bool b = value is bool v && v;
        if (p is string s && s == "invert") b = !b;
        return b ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => Binding.DoNothing;
}

/// <summary>
/// Formats numbers for value boxes (ConverterParameter is "format|suffix", e.g. "0|%" or "0.00") and
/// parses user input leniently: accepts "." or "," as decimal separator and ignores %, ° and spaces.
/// </summary>
public sealed class NumberConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c)
    {
        var parts = (p as string ?? "0").Split('|');
        var text = value is IFormattable f ? f.ToString(parts[0], CultureInfo.CurrentCulture) : value?.ToString() ?? "";
        return parts.Length > 1 ? text + parts[1] : text;
    }

    public object ConvertBack(object value, Type t, object p, CultureInfo c)
    {
        var s = new string((value as string ?? "").Where(ch => char.IsDigit(ch) || ch is '.' or ',' or '-').ToArray()).Replace(',', '.');
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : Binding.DoNothing;
    }
}

public sealed class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type t, object p, CultureInfo c)
    {
        bool has = value != null && !(value is string s && string.IsNullOrWhiteSpace(s)) && !(value is int i && i == 0);
        if (p is string str && str == "invert") has = !has;
        return has ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => Binding.DoNothing;
}

/// <summary>Binds RadioButtons to an enum: ConverterParameter is the enum member name.</summary>
public sealed class EnumEqualsConverter : IValueConverter
{
    public object Convert(object? value, Type t, object p, CultureInfo c) => value?.ToString() == p?.ToString();
    public object ConvertBack(object value, Type t, object p, CultureInfo c)
        => value is true && p is string s ? Enum.Parse(t.IsEnum ? t : Nullable.GetUnderlyingType(t)!, s) : Binding.DoNothing;
}

public sealed class EnumToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type t, object p, CultureInfo c)
    {
        var names = (p as string ?? "").Split('|');
        return names.Contains(value?.ToString()) ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => Binding.DoNothing;
}

public sealed class HealthBrushConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c)
    {
        bool soft = p is string s && s == "soft";
        string key = value switch
        {
            HealthLevel.Ok => "Good", HealthLevel.Info => "Info", HealthLevel.Warning => "Warn", HealthLevel.Error => "Bad", _ => "Info",
        };
        return Application.Current.FindResource(key + (soft ? "SoftBrush" : "Brush"));
    }
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => Binding.DoNothing;
}

public sealed class HealthGlyphConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => value switch
    {
        HealthLevel.Ok => "", HealthLevel.Info => "", HealthLevel.Warning => "", HealthLevel.Error => "", _ => "",
    };
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => Binding.DoNothing;
}

// ═════════════════════ Attached behaviors ═════════════════════

public static class SliderAssist
{
    /// <summary>Value restored on double-click (NaN = disabled). Also enables mouse-wheel stepping.</summary>
    public static readonly DependencyProperty ResetValueProperty = DependencyProperty.RegisterAttached(
        "ResetValue", typeof(double), typeof(SliderAssist), new PropertyMetadata(double.NaN, OnChanged));

    public static double GetResetValue(DependencyObject d) => (double)d.GetValue(ResetValueProperty);
    public static void SetResetValue(DependencyObject d, double v) => d.SetValue(ResetValueProperty, v);

    static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Slider s) return;
        s.MouseDoubleClick -= OnDoubleClick;
        s.PreviewMouseWheel -= OnWheel;
        s.MouseDoubleClick += OnDoubleClick;
        s.PreviewMouseWheel += OnWheel;
    }

    static void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is Slider s && !double.IsNaN(GetResetValue(s)) && e.ChangedButton == MouseButton.Left)
        {
            s.Value = GetResetValue(s);
            e.Handled = true;
        }
    }

    static void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not Slider s || !s.IsEnabled) return;
        // Only steal the wheel when the pointer is right over the slider and Ctrl isn't held for zoom.
        double step = s.SmallChange > 0 ? s.SmallChange : 1;
        s.Value = Math.Clamp(s.Value + Math.Sign(e.Delta) * step, s.Minimum, s.Maximum);
        e.Handled = true;
    }
}

public static class TextBoxAssist
{
    /// <summary>Pushes the binding when Enter is pressed and selects all on focus.</summary>
    public static readonly DependencyProperty CommitOnEnterProperty = DependencyProperty.RegisterAttached(
        "CommitOnEnter", typeof(bool), typeof(TextBoxAssist), new PropertyMetadata(false, OnChanged));

    public static bool GetCommitOnEnter(DependencyObject d) => (bool)d.GetValue(CommitOnEnterProperty);
    public static void SetCommitOnEnter(DependencyObject d, bool v) => d.SetValue(CommitOnEnterProperty, v);

    static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox tb) return;
        tb.KeyDown -= OnKey;
        tb.GotKeyboardFocus -= OnFocus;
        if (e.NewValue is true) { tb.KeyDown += OnKey; tb.GotKeyboardFocus += OnFocus; }
    }

    static void OnFocus(object sender, KeyboardFocusChangedEventArgs e) => ((TextBox)sender).SelectAll();

    static void OnKey(object sender, KeyEventArgs e)
    {
        var tb = (TextBox)sender;
        if (e.Key == Key.Enter)
        {
            tb.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            tb.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            tb.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }
}

// ═════════════════════ Curve preview ═════════════════════

/// <summary>Draws the resulting tone curves (R, G, B) like a mini curves editor.</summary>
public sealed class CurveView : FrameworkElement
{
    public static readonly DependencyProperty SettingsProperty = DependencyProperty.Register(
        nameof(Settings), typeof(ColorSettings), typeof(CurveView), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty VersionProperty = DependencyProperty.Register(
        nameof(Version), typeof(int), typeof(CurveView), new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

    public ColorSettings? Settings { get => (ColorSettings?)GetValue(SettingsProperty); set => SetValue(SettingsProperty, value); }
    public int Version { get => (int)GetValue(VersionProperty); set => SetValue(VersionProperty, value); }

    static readonly Pen GridPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)), 1));
    static readonly Pen DiagPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(50, 255, 255, 255)), 1) { DashStyle = new DashStyle([3, 4], 0) });
    static readonly Pen RedPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0xFF, 0x5C, 0x7A)), 2));
    static readonly Pen GreenPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x4A, 0xDE, 0x80)), 2));
    static readonly Pen BluePen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x60, 0xA5, 0xFA)), 2));
    static readonly Pen WhitePen = Freeze(new Pen(new LinearGradientBrush(Color.FromRgb(0x9B, 0x8B, 0xFF), Color.FromRgb(0x22, 0xD3, 0xEE), 0), 2.25));

    static Pen Freeze(Pen p) { p.Freeze(); return p; }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 10 || h < 10) return;
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0x0E, 0x11, 0x17)), null, new Rect(0, 0, w, h), 10, 10);
        for (int i = 1; i < 4; i++)
        {
            dc.DrawLine(GridPen, new Point(w * i / 4, 0), new Point(w * i / 4, h));
            dc.DrawLine(GridPen, new Point(0, h * i / 4), new Point(w, h * i / 4));
        }
        dc.DrawLine(DiagPen, new Point(0, h), new Point(w, 0));
        var s = Settings;
        if (s == null) return;

        const double pad = 2;
        Geometry Curve(ChannelValues ch)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                for (int i = 0; i <= 64; i++)
                {
                    double x = i / 64.0;
                    double y = GammaMath.Map(x, ch);
                    var pt = new Point(pad + x * (w - 2 * pad), h - pad - y * (h - 2 * pad));
                    if (i == 0) ctx.BeginFigure(pt, false, false); else ctx.LineTo(pt, true, true);
                }
            }
            g.Freeze();
            return g;
        }

        if (s.Red.SameAs(s.Green) && s.Green.SameAs(s.Blue))
        {
            dc.DrawGeometry(null, WhitePen, Curve(s.Red));
        }
        else
        {
            dc.DrawGeometry(null, BluePen, Curve(s.Blue));
            dc.DrawGeometry(null, GreenPen, Curve(s.Green));
            dc.DrawGeometry(null, RedPen, Curve(s.Red));
        }
    }
}

// ═════════════════════ Hotkey recorder ═════════════════════

/// <summary>A text box that records a global shortcut. Backspace/Delete clears, Esc cancels.</summary>
public sealed class HotkeyBox : TextBox
{
    public static readonly DependencyProperty HotkeyProperty = DependencyProperty.Register(
        nameof(Hotkey), typeof(Hotkey), typeof(HotkeyBox),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((HotkeyBox)d).Refresh()));

    public Hotkey? Hotkey { get => (Hotkey?)GetValue(HotkeyProperty); set => SetValue(HotkeyProperty, value); }

    public HotkeyBox()
    {
        // Subclasses don't inherit implicit styles; use the app's dark TextBox style.
        SetResourceReference(StyleProperty, typeof(TextBox));
        IsReadOnly = true;
        IsReadOnlyCaretVisible = false;
        Cursor = Cursors.Hand;
        MinWidth = 180;
        ToolTip = "Click, then hold up to 4 keys and let go. Backspace clears, Esc cancels.";
        Loaded += (_, _) => Refresh();
    }

    /// <summary>Raised when recording starts/stops so the app can pause its own shortcuts meanwhile.</summary>
    public static event Action<bool>? RecordingChanged;

    readonly List<uint> _pressed = [];
    string? _message;

    void Refresh()
    {
        if (!IsKeyboardFocused) { Text = Hotkey?.ToString() is { Length: > 0 } s ? s : "Not set"; return; }
        Text = _pressed.Count > 0 ? new Hotkey(_pressed).ToString() + " …" : _message ?? "Press up to 4 keys…";
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        _pressed.Clear(); _message = null;
        RecordingChanged?.Invoke(true);
        Refresh();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        _pressed.Clear(); _message = null;
        RecordingChanged?.Invoke(false);
        Refresh();
    }

    static uint Vk(KeyEventArgs e)
    {
        var key = e.Key switch { Key.System => e.SystemKey, Key.ImeProcessed => e.ImeProcessedKey, _ => e.Key };
        return key == Key.None ? 0 : Hotkey.NormalizeKey((uint)KeyInterop.VirtualKeyFromKey(key));
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        e.Handled = true;
        uint vk = Vk(e);
        if (vk == 0 || e.IsRepeat) return;
        if (_pressed.Count == 0)
        {
            if (vk == 0x1B) { Keyboard.ClearFocus(); return; }                       // Esc: cancel
            if (vk is 0x08 or 0x2E) { Hotkey = null; Keyboard.ClearFocus(); return; } // Backspace/Delete: clear
            if (vk == 0x09) { e.Handled = false; return; }                            // Tab: move focus
        }
        if (_pressed.Contains(vk)) return;
        if (_pressed.Count >= Hotkey.MaxKeys) { _message = $"Max {Hotkey.MaxKeys} keys"; return; }
        _pressed.Add(vk);
        _message = null;
        Refresh();
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        e.Handled = true;
        if (_pressed.Count == 0) return;
        // Commit as soon as the first key is released.
        var candidate = new Hotkey(_pressed);
        _pressed.Clear();
        if (candidate.Problem is { } problem)
        {
            _message = problem + ". Try again…";
            Refresh();
            return;
        }
        Hotkey = candidate;
        Keyboard.ClearFocus();
    }
}

/// <summary>Keeps a ToggleButton-style popup closed when the user clicks elsewhere.</summary>
public static class PopupHelper
{
    public static void OpenContextMenu(FrameworkElement target)
    {
        if (target.ContextMenu == null) return;
        target.ContextMenu.PlacementTarget = target;
        target.ContextMenu.Placement = PlacementMode.Bottom;
        target.ContextMenu.DataContext = target.DataContext;
        target.ContextMenu.IsOpen = true;
    }
}
