using System.IO;
using System.IO.Compression;
using System.Text.Json;
using ChromaSwitch.Core;
using ChromaSwitch.Services;

namespace ChromaSwitch.Tests;

public class DesktopDefaultsAndBackupTests
{
    [Fact]
    public void Old_profiles_use_shared_colors_and_custom_monitors_have_independent_values()
    {
        var profile = JsonSerializer.Deserialize<Profile>("{}", SettingsStore.Json)!;
        profile.Sanitize();
        profile.MonitorColors["panel-a"] = profile.Color.Clone();
        profile.MonitorColors["panel-a"].Hue = 35;
        Assert.Equal(35, profile.ColorFor("PANEL-A").Hue);
        Assert.Same(profile.Color, profile.ColorFor("panel-b"));
        var clone = profile.Clone(false);
        clone.MonitorColors["panel-a"].Hue = 82;
        Assert.Equal(35, profile.ColorFor("panel-a").Hue);
        profile.MonitorColors.Remove("panel-a");
        Assert.Same(profile.Color, profile.ColorFor("panel-a"));
    }

    [Fact]
    public void Disabling_desktop_control_releases_neutral_and_preserves_saved_colors()
    {
        var desktop = new Profile { IsDefault = true };
        desktop.MonitorColors["panel"] = new ColorSettings { Hue = 35 };
        desktop.DesktopManagement["panel"] = false;
        Assert.True(AppController.ReleasedDesktopColor(desktop, "panel").IsNeutral);
        Assert.Equal(35, desktop.ColorFor("panel").Hue);
        desktop.DesktopManagement["panel"] = true;
        Assert.Same(desktop.ColorFor("panel"), AppController.ReleasedDesktopColor(desktop, "panel"));
    }

    [Fact]
    public void Moving_a_game_restores_each_desktop_look()
    {
        var desktop = new Profile { IsDefault = true };
        var a = new DisplayInfo { Id = "A", GdiName = "DISPLAY1", IsPrimary = true };
        var b = new DisplayInfo { Id = "B", GdiName = "DISPLAY2" };
        desktop.MonitorColors[b.Id] = new ColorSettings { Hue = 35 };
        var game = new Profile { Target = MonitorTarget.GameMonitor };
        Assert.Same(game.Color, AppController.DesktopOrGameColor(desktop, game, a, a.GdiName, false));
        Assert.Same(desktop.ColorFor(b.Id), AppController.DesktopOrGameColor(desktop, game, b, a.GdiName, false));
        Assert.Same(desktop.Color, AppController.DesktopOrGameColor(desktop, game, a, b.GdiName, false));
        Assert.Same(game.Color, AppController.DesktopOrGameColor(desktop, game, b, b.GdiName, false));
        Assert.Same(desktop.ColorFor(b.Id), AppController.DesktopOrGameColor(desktop, null, b, null, false));
        Assert.True(AppController.DesktopOrGameColor(desktop, game, b, b.GdiName, true).IsNeutral);
    }

    [Fact]
    public void Full_backup_restores_settings_and_reference_files_together()
    {
        using var temp = new TempFolder();
        var source = Path.Combine(temp.Path, "source");
        var dest = Directory.CreateDirectory(Path.Combine(temp.Path, "destination")).FullName;
        var settings = new AppSettings { ShowOsd = false, CaptureHotkey = new Hotkey(2, 0x77) };
        settings.Sanitize();
        settings.Default.DesktopManagement["second"] = false;
        settings.Default.MonitorColors["second"] = new ColorSettings { Hue = 75 };
        Directory.CreateDirectory(Path.Combine(source, "references"));
        var name = Path.Combine("references", $"{settings.Default.Id:N}.png");
        byte[] pixels = [1, 2, 3, 4];
        File.WriteAllBytes(Path.Combine(source, name), pixels);
        var backup = Path.Combine(temp.Path, "setup.csbackup");
        SetupBackup.Write(backup, source, settings);
        File.WriteAllText(Path.Combine(dest, "old.txt"), "previous");
        SetupBackup.Prepare(backup, dest);
        Assert.True(File.Exists(Path.Combine(dest, "old.txt")));
        Assert.True(SetupBackup.Activate(dest));
        Assert.False(SetupBackup.Activate(dest));
        Assert.Equal(pixels, File.ReadAllBytes(Path.Combine(dest, name)));
        var restored = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Path.Combine(dest, "settings.json")), SettingsStore.Json)!;
        Assert.False(restored.ShowOsd);
        Assert.Equal(settings.Default.Id, restored.Default.Id);
        Assert.False(restored.Default.DesktopManagement["second"]);
        Assert.Equal(75, restored.Default.ColorFor("second").Hue);
        Assert.True(settings.CaptureHotkey.SameAs(restored.CaptureHotkey));
        Assert.Single(Directory.GetDirectories(temp.Path, "destination.before-restore-*"));
    }

    [Fact]
    public void Invalid_archive_leaves_existing_setup_in_place()
    {
        using var temp = new TempFolder();
        var data = Directory.CreateDirectory(Path.Combine(temp.Path, "data")).FullName;
        var settings = new AppSettings();
        settings.Sanitize();
        var backup = Path.Combine(temp.Path, "setup.csbackup");
        SetupBackup.Write(backup, data, settings);
        using (var zip = ZipFile.Open(backup, ZipArchiveMode.Update)) zip.CreateEntry("../outside.png");
        Assert.Throws<InvalidDataException>(() => SetupBackup.Prepare(backup, data));
        Assert.False(SetupBackup.Activate(data));
        Assert.False(File.Exists(Path.Combine(temp.Path, "outside.png")));
    }

    sealed class TempFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory().FullName;
        public void Dispose() => Directory.Delete(Path, true);
    }
}
