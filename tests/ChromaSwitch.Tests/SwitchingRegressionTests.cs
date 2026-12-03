using ChromaSwitch.Core;
using ChromaSwitch.Detection;
using ChromaSwitch.Services;

namespace ChromaSwitch.Tests;

public class SwitchingRegressionTests
{
    static readonly DisplayInfo Main = new() { Id = "panel-a", GdiName = "DISPLAY1", IsPrimary = true };
    static readonly DisplayInfo Other = new() { Id = "panel-b", GdiName = "DISPLAY2" };
    static ProcessIdentity Process(uint pid, string exe) => new(pid, exe, null);
    static Profile Game(string exe, ActivationMode mode = ActivationMode.Focused) => new()
    {
        Name = exe, Activation = mode, Target = MonitorTarget.GameMonitor,
        Rules = [new MatchRule(RuleKind.ExeName, exe)],
    };

    [Fact]
    public void Focused_match_wins_then_running_rule_resumes_then_default()
    {
        var a = Game("a.exe");
        var b = Game("b.exe", ActivationMode.Running);
        var running = new[] { Process(1, "a.exe"), Process(2, "b.exe") };
        Assert.Same(a, SwitchingPolicy.Automatic([b, a], running[0], running));
        Assert.Same(b, SwitchingPolicy.Automatic([b, a], Process(3, "editor.exe"), running));
        Assert.Null(SwitchingPolicy.Automatic([b, a], null, [running[0]]));
    }

    [Fact]
    public void Changing_activation_takes_effect_without_a_foreground_change()
    {
        var p = Game("game.exe");
        var running = new[] { Process(1, "game.exe") };
        Assert.Null(SwitchingPolicy.Automatic([p], null, running));
        p.Activation = ActivationMode.Running;
        Assert.Same(p, SwitchingPolicy.Automatic([p], null, running));
        p.Activation = ActivationMode.Focused;
        Assert.Null(SwitchingPolicy.Automatic([p], null, running));
    }

    [Fact]
    public void Disabled_deleted_and_ruleless_profiles_cannot_win()
    {
        var p = Game("game.exe", ActivationMode.Running);
        var proc = Process(1, "game.exe");
        p.Enabled = false;
        Assert.Null(SwitchingPolicy.Automatic([p], proc, [proc]));
        p.Enabled = true; p.Rules.Clear();
        Assert.Null(SwitchingPolicy.Automatic([p], proc, [proc]));
        Assert.Null(SwitchingPolicy.Automatic([], proc, [proc]));
    }

    [Fact]
    public void Running_profiles_use_list_priority_when_no_game_has_focus()
    {
        var a = Game("a.exe", ActivationMode.Running);
        var b = Game("b.exe", ActivationMode.Running);
        var running = new[] { Process(1, "a.exe"), Process(2, "b.exe") };
        Assert.Same(a, SwitchingPolicy.Automatic([a,b], null, running));
        Assert.Same(b, SwitchingPolicy.Automatic([b,a], null, running));
        Assert.Same(a, SwitchingPolicy.Automatic([b,a], running[0], running));
    }

    [Fact]
    public void Same_exe_in_different_folders_is_matched_by_full_path()
    {
        var p = new Profile { Activation = ActivationMode.Running, Rules = [new MatchRule(RuleKind.Folder, @"C:\Games\A")] };
        var first = new ProcessIdentity(1, "game.exe", @"C:\Games\B\game.exe");
        var second = new ProcessIdentity(2, "game.exe", @"C:\Games\A\game.exe");
        Assert.Null(SwitchingPolicy.Automatic([p], null, [first]));
        Assert.Same(p, SwitchingPolicy.Automatic([p], null, [first,second]));
        Assert.Null(SwitchingPolicy.Automatic([p], null, [first]));
    }

    [Theory]
    [InlineData(MonitorTarget.All, true, true)]
    [InlineData(MonitorTarget.Main, true, false)]
    [InlineData(MonitorTarget.GameMonitor, false, true)]
    [InlineData(MonitorTarget.Selected, false, true)]
    public void Target_modes_choose_the_expected_displays(MonitorTarget target, bool main, bool other)
    {
        var p = new Profile { Target = target, MonitorIds = ["PANEL-B"] };
        Assert.Equal(main, SwitchingPolicy.Targets(p, Main, "display2"));
        Assert.Equal(other, SwitchingPolicy.Targets(p, Other, "display2"));
    }

    [Fact]
    public void Empty_or_disconnected_selection_never_colors_unselected_displays()
    {
        var p = new Profile { Target = MonitorTarget.Selected };
        Assert.False(SwitchingPolicy.Targets(p, Main, null));
        Assert.False(SwitchingPolicy.Targets(p, Other, null));
        p.MonitorIds.Add("unplugged");
        Assert.False(SwitchingPolicy.Targets(p, Main, null));
        p.Target = MonitorTarget.GameMonitor;
        Assert.True(SwitchingPolicy.Targets(p, Main, null));
        Assert.False(SwitchingPolicy.Targets(p, Other, null));
    }

    [Fact]
    public void Moving_window_restores_distinct_desktop_colors_on_previous_monitor()
    {
        var desktop = new Profile { IsDefault = true };
        desktop.MonitorColors[Main.Id] = new() { Vibrance = 55 };
        desktop.MonitorColors[Other.Id] = new() { Vibrance = 65 };
        var game = Game("game.exe");
        game.Color.Vibrance = 80;
        foreach (var position in new[] { Main, Other, Main, Other })
        {
            var opposite = position == Main ? Other : Main;
            Assert.Equal(80, AppController.DesktopOrGameColor(desktop, game, position, position.GdiName, false).Vibrance);
            Assert.Equal(desktop.ColorFor(opposite.Id).Vibrance,
                AppController.DesktopOrGameColor(desktop, game, opposite, position.GdiName, false).Vibrance);
        }
    }

    [Fact]
    public void Preview_toggle_reverts_to_baseline_and_leaving_editor_commits_saved_edits()
    {
        var desktop = new Profile { IsDefault = true };
        desktop.MonitorColors[Other.Id] = new() { Vibrance = 60 };
        var editor = new EditorColors();
        editor.Select(desktop);
        desktop.MonitorColors[Other.Id].Vibrance = 85;
        Assert.Equal(60, editor.Resolve(desktop, Other.Id, false).Vibrance);
        Assert.Equal(85, editor.Resolve(desktop, Other.Id, true).Vibrance);
        Assert.Equal(60, editor.Resolve(desktop, Other.Id, false).Vibrance);
        Assert.Equal(50, editor.Resolve(desktop, Main.Id, true).Vibrance);
        editor.Select(null);
        Assert.Equal(85, editor.Resolve(desktop, Other.Id, false).Vibrance);
    }

    [Fact]
    public void Refreshing_same_editor_does_not_replace_the_baseline()
    {
        var p = Game("a.exe");
        var editor = new EditorColors();
        Assert.True(editor.Select(p));
        p.Color.Vibrance = 90;
        Assert.False(editor.Select(p));
        Assert.Equal(50, editor.Resolve(p, Main.Id, false).Vibrance);
        var other = Game("b.exe"); other.Color.Vibrance = 70;
        Assert.Equal(70, editor.Resolve(other, Other.Id, false).Vibrance);
        editor.Select(other);
        Assert.Equal(90, editor.Resolve(p, Main.Id, false).Vibrance);
    }

    [Fact]
    public void Switching_profiles_or_returning_after_focus_loss_starts_a_new_baseline()
    {
        var p = Game("a.exe"); var editor = new EditorColors();
        editor.Select(p); p.Color.Vibrance = 90;
        editor.Select(null); editor.Select(p);
        p.Color.Vibrance = 75;
        Assert.Equal(90, editor.Resolve(p, Main.Id, false).Vibrance);
        Assert.Equal(75, editor.Resolve(p, Main.Id, true).Vibrance);
    }

    [Fact]
    public void Repeated_evaluation_does_not_restart_an_in_progress_transition()
    {
        var state = new DisplayState { Display = Main, Current = new() { Vibrance = 55 }, Target = new() { Vibrance = 80 } };
        Assert.False(SwitchingPolicy.NeedsTargetUpdate(state, new() { Vibrance = 80 }, true, false));
        Assert.True(SwitchingPolicy.NeedsTargetUpdate(state, new() { Vibrance = 65 }, true, false));
        Assert.True(SwitchingPolicy.NeedsTargetUpdate(state, state.Target, true, true));
        // A failed or interrupted write must be retried after the transition ends.
        Assert.True(SwitchingPolicy.NeedsTargetUpdate(state, state.Target, false, false));
        state.Current = state.Target.Clone();
        Assert.False(SwitchingPolicy.NeedsTargetUpdate(state, state.Target, false, false));
    }

    [Theory]
    [InlineData(MonitorTarget.All)]
    [InlineData(MonitorTarget.Main)]
    [InlineData(MonitorTarget.Selected)]
    [InlineData(MonitorTarget.GameMonitor)]
    public void Panic_color_beats_every_profile_target(MonitorTarget target)
    {
        var p = Game("game.exe"); p.Target = target; p.Color.Hue = 80;
        var desktop = new Profile { IsDefault = true, Color = new() { Hue = 90 } };
        foreach (var display in new[] { Main, Other })
            Assert.True(AppController.DesktopOrGameColor(desktop, p, display, Other.GdiName, true).IsNeutral);
    }
}
