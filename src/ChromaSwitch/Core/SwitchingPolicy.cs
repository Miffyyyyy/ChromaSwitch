using ChromaSwitch.Detection;

namespace ChromaSwitch.Core;

/// <summary>Hardware-independent rules used by the controller and regression tests.</summary>
internal static class SwitchingPolicy
{
    public static Profile? Automatic(IEnumerable<Profile> profiles, ProcessIdentity? foreground,
        IReadOnlyCollection<ProcessIdentity> running)
    {
        var eligible = profiles.Where(p => !p.IsDefault && p.Enabled && p.Rules.Count > 0).ToList();
        return (foreground == null ? null : eligible.FirstOrDefault(p => RuleMatcher.Matches(p, foreground)))
            ?? eligible.FirstOrDefault(p => p.Activation == ActivationMode.Running && running.Any(proc => RuleMatcher.Matches(p, proc)));
    }

    public static bool Targets(Profile profile, DisplayInfo display, string? gameDisplay) => profile.Target switch
    {
        MonitorTarget.All => true,
        MonitorTarget.Main => display.IsPrimary,
        MonitorTarget.GameMonitor => gameDisplay == null ? display.IsPrimary :
            string.Equals(display.GdiName, gameDisplay, StringComparison.OrdinalIgnoreCase),
        // An empty selection means no selected monitors, never every monitor.
        MonitorTarget.Selected => profile.MonitorIds.Contains(display.Id, StringComparer.OrdinalIgnoreCase),
        _ => false,
    };

    public static bool NeedsTargetUpdate(DisplayState state, ColorSettings target, bool animating, bool force) =>
        force || !state.Target.SameAs(target) || (!animating && !state.Current.SameAs(target));
}

/// <summary>Edits are saved immediately, but preview-off keeps the pre-edit colors until leaving the editor.</summary>
internal sealed class EditorColors
{
    Profile? _baseline;
    public bool Select(Profile? profile)
    {
        if (_baseline?.Id == profile?.Id) return false;
        _baseline = profile?.Clone(false);
        return true;
    }

    public ColorSettings Resolve(Profile profile, string displayId, bool preview) =>
        !preview && _baseline?.Id == profile.Id
            ? (profile.IsDefault ? _baseline.ColorFor(displayId) : _baseline.Color)
            : (profile.IsDefault ? profile.ColorFor(displayId) : profile.Color);
}
