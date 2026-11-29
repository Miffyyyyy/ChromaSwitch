using System.Windows.Controls;

namespace ChromaSwitch.UI.Views;

public partial class SettingsPage : UserControl { public SettingsPage() => InitializeComponent(); }
public partial class SystemPage : UserControl { public SystemPage() => InitializeComponent(); }
public partial class AboutPage : UserControl
{
    public AboutPage() => InitializeComponent();
    void Author_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) => Services.Shell.Open(Services.AppInfo.GitHubProfile);
}

public partial class AddGameOverlay : UserControl
{
    public AddGameOverlay()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) Dispatcher.BeginInvoke(() => SearchBox.Focus(), System.Windows.Threading.DispatcherPriority.Input);
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape && DataContext is ViewModels.AddGameViewModel vm) { vm.CloseCommand.Execute(null); e.Handled = true; }
        };
    }
}
