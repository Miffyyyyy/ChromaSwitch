using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using ChromaSwitch.ViewModels;

namespace ChromaSwitch.UI.Views;

public partial class ProfilesPage : UserControl
{
    public ProfilesPage() => InitializeComponent();

    MainViewModel? Vm => DataContext as MainViewModel;

    static MenuItem Item(string header, string glyph, ICommand? command, object? parameter = null, string? gesture = null)
    {
        var mi = new MenuItem
        {
            Header = header, Command = command, CommandParameter = parameter, InputGestureText = gesture ?? "",
            Icon = new TextBlock { Text = glyph, FontFamily = (System.Windows.Media.FontFamily)Application.Current.FindResource("IconFont"), FontSize = 13 },
        };
        return mi;
    }

    static void Open(FrameworkElement target, ContextMenu menu)
    {
        menu.PlacementTarget = target;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    void ListMore_Click(object sender, RoutedEventArgs e)
    {
        if (Vm == null) return;
        var m = new ContextMenu();
        m.Items.Add(Item("Add game…", "", Vm.AddGameCommand));
        m.Items.Add(Item("New empty profile", "", Vm.NewEmptyCommand));
        m.Items.Add(new Separator());
        m.Items.Add(Item("Import share code…", "", Vm.ImportCodeCommand));
        Open((FrameworkElement)sender, m);
    }

    void ProfileMore_Click(object sender, RoutedEventArgs e)
    {
        if (Vm?.Selected is not { } p) return;
        var m = new ContextMenu();
        m.Items.Add(Item("Duplicate", "", Vm.DuplicateCommand, p));
        m.Items.Add(Item("Copy share code", "", Vm.ExportCodeCommand, p));
        if (!p.IsDefault)
        {
            m.Items.Add(Item("Copy colors from Default", "", p.CopyDefaultCommand));
            m.Items.Add(new Separator());
            m.Items.Add(Item("Move up (higher priority)", "", Vm.MoveUpCommand, p));
            m.Items.Add(Item("Move down", "", Vm.MoveDownCommand, p));

        }
        Open((FrameworkElement)sender, m);
    }

    void ColorScope_Click(object sender, RoutedEventArgs e)
    {
        if (Vm?.Selected is not { IsDefault: true } p) return;
        var menu = new ContextMenu();
        var shared = new MenuItem { Header = "Shared default" };
        shared.Click += (_, _) => p.EditDisplay(null);
        menu.Items.Add(shared);
        foreach (var monitor in p.DesktopMonitors)
        {
            var item = new MenuItem { Header = monitor.Label, ToolTip = monitor.Detail };
            item.Click += (_, _) => p.EditDisplay(monitor.Id);
            menu.Items.Add(item);
        }
        Open((FrameworkElement)sender, menu);
    }

    void UseShared_Click(object sender, RoutedEventArgs e) => Vm?.Selected?.UseSharedDefault();

    void Templates_Click(object sender, RoutedEventArgs e)
    {
        if (Vm?.Selected is not { } p) return;
        var m = new ContextMenu();
        if (Vm.CanImportNvcp)
        {
            var nv = Item("From NVIDIA Control Panel", "", null);
            nv.Click += async (_, _) => await Vm.ImportNvcp(p);
            m.Items.Add(nv);
            m.Items.Add(new Separator());
        }
        foreach (var t in p.Templates)
        {
            var mi = new MenuItem
            {
                Command = p.ApplyTemplateCommand,
                CommandParameter = t,
                Header = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = t.Name, FontWeight = FontWeights.SemiBold },
                        new TextBlock { Text = t.Description, FontSize = 11.5, Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("Text2Brush") },
                    },
                },
            };
            m.Items.Add(mi);
        }
        Open((FrameworkElement)sender, m);
    }
}
