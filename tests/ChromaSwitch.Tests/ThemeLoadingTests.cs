using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using ChromaSwitch.UI;
using ChromaSwitch.UI.Views;

namespace ChromaSwitch.Tests;

public class ThemeLoadingTests
{
    [Fact]
    public void Health_page_loads_and_updates_resources_in_both_themes()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new App();
                app.InitializeComponent();
                AppTheme.Apply(false);
                var page = new SystemPage();
                page.Measure(new Size(900, 700));
                page.Arrange(new Rect(0, 0, 900, 700));
                page.UpdateLayout();
                var dark = ((SolidColorBrush)app.FindResource("TextBrush")).Color;
                AppTheme.Apply(true);
                page.UpdateLayout();
                var light = ((SolidColorBrush)app.FindResource("TextBrush")).Color;
                Assert.NotEqual(dark, light);
                Assert.IsType<System.Windows.Data.IValueConverter>(app.FindResource("HealthBrush"), exactMatch: false);
                app.Shutdown();
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "Theme loading timed out");
        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
