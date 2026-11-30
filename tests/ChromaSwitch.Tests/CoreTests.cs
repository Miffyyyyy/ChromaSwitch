using System.Windows.Threading;
using ChromaSwitch.Core;
using ChromaSwitch.Core.Vendors;
using ChromaSwitch.Detection;
using ChromaSwitch.Services;
using ChromaSwitch.ViewModels;

namespace ChromaSwitch.Tests;

public class GammaMathTests
{
    [Fact]
    public void Neutral_settings_produce_identity_ramp()
    {
        var ramp = GammaMath.BuildRamp(ColorSettings.Neutral);
        for (int i = 0; i < 256; i++)
            Assert.InRange(ramp[i], i * 257 - 1, i * 257 + 1);
        Assert.True(GammaMath.IsIdentity(ramp));
    }

    [Fact]
    public void Driver_reported_identity_is_recognized()
    {
        var ramp = new ushort[768];
        for (int k = 0; k < 768; k++) ramp[k] = (ushort)((k % 256) << 8);
        Assert.True(GammaMath.IsIdentity(ramp));
    }

    [Fact]
    public void Brightness_matches_nvcp_plus_minus_twenty_percent()
    {
        var ch = new ChannelValues { Brightness = 100 };
        Assert.Equal(0.2, GammaMath.Map(0, ch), 3);
        ch.Brightness = 0;
        Assert.Equal(0.8, GammaMath.Map(1, ch), 3);
    }

    [Fact]
    public void Contrast_100_is_a_mild_1_2x_gain_not_a_crush()
    {
        var ch = new ChannelValues { Contrast = 100 };
        Assert.Equal(0.5, GammaMath.Map(0.5, ch), 3);
        Assert.Equal(0.5 + 0.25 * 1.2, GammaMath.Map(0.75, ch), 3);
        Assert.True(GammaMath.Map(0.1, ch) > 0); // dark detail survives
    }

    [Theory]
    [InlineData(50, 50, 1.0)]
    [InlineData(60, 50, 1.0)]
    [InlineData(50, 70, 1.2)]
    [InlineData(45, 40, 0.8)]
    [InlineData(55, 58, 1.6)]
    public void Ramp_is_monotonic(double b, double c, double g)
    {
        var s = new ColorSettings();
        foreach (var ch in new[] { s.Red, s.Green, s.Blue }) { ch.Brightness = b; ch.Contrast = c; ch.Gamma = g; }
        var ramp = GammaMath.BuildRamp(s);
        for (int i = 1; i < 256; i++) Assert.True(ramp[i] >= ramp[i - 1]);
    }

    [Theory]
    [InlineData(50, 50, 1.0)]
    [InlineData(60, 50, 1.0)]
    [InlineData(50, 60, 1.0)]
    [InlineData(50, 50, 1.4)]
    [InlineData(45, 55, 0.85)]
    public void Fit_recovers_the_settings_that_made_a_ramp(double b, double c, double g)
    {
        var s = new ColorSettings();
        foreach (var ch in new[] { s.Red, s.Green, s.Blue }) { ch.Brightness = b; ch.Contrast = c; ch.Gamma = g; }
        var ramp = GammaMath.BuildRamp(s);
        var fit = GammaMath.Fit(ramp, 0);
        // The fit must reproduce the curve, even if a different parameter combination is chosen.
        var refit = new ColorSettings { Red = fit, Green = fit, Blue = fit };
        Assert.True(GammaMath.MaxDifference(ramp, GammaMath.BuildRamp(refit)) < 900, $"fit {fit.Brightness}/{fit.Contrast}/{fit.Gamma}");
    }

    [Fact]
    public void Blend_toward_identity_endpoints()
    {
        var s = new ColorSettings { Red = new() { Gamma = 2 }, Green = new() { Gamma = 2 }, Blue = new() { Gamma = 2 } };
        var ramp = GammaMath.BuildRamp(s);
        Assert.Equal(ramp, GammaMath.BlendTowardIdentity(ramp, 1));
        Assert.True(GammaMath.IsIdentity(GammaMath.BlendTowardIdentity(ramp, 0)));
    }
}

public class ShortcutMigrationTests
{
    [Fact]
    public void Old_four_key_defaults_become_short_ones_but_custom_ones_stay()
    {
        const uint cas = Interop.Native.MOD_CONTROL | Interop.Native.MOD_ALT | Interop.Native.MOD_SHIFT;
        var custom = new Hotkey([0x11, 0x47]); // Ctrl+G, set by the user
        var s = new AppSettings
        {
            SchemaVersion = 1,
            PanicHotkey = new Hotkey(cas, 0x52),
            ToggleAutoHotkey = new Hotkey(cas, 0x53),
            CycleHotkey = custom,
            CaptureHotkey = null,
        };
        s.Sanitize();
        Assert.Equal("Ctrl + F9", s.PanicHotkey!.ToString());
        Assert.Equal("Ctrl + F10", s.ToggleAutoHotkey!.ToString());
        Assert.True(s.CycleHotkey!.SameAs(custom));
        Assert.Equal("Alt + P", s.CaptureHotkey!.ToString());
        Assert.Equal(AppSettings.CurrentSchema, s.SchemaVersion);
    }
}

public class CaptureTests
{
    [Fact]
    public void Blank_frames_are_detected()
    {
        var black = new CapturedFrame(64, 36, 256, new byte[256 * 36], "test");
        Assert.True(black.IsBlank);
        var px = new byte[256 * 36];
        for (int i = 0; i < px.Length; i += 4) { px[i] = 40; px[i + 1] = 90; px[i + 2] = 160; }
        Assert.False(new CapturedFrame(64, 36, 256, px, "test").IsBlank);
    }
}

public class NvcpColorTests
{
    [Fact]
    public void Encodes_like_the_nvidia_control_panel()
    {
        // Captured from NVCP: brightness 50 %, contrast 57.5 % -> 103, gamma 1.00 -> 100; brightness 90 % -> 116.
        var s = new ColorSettings();
        foreach (var ch in new[] { s.Red, s.Green, s.Blue }) { ch.Brightness = 90; ch.Contrast = 57.5; ch.Gamma = 1.0; }
        Assert.Equal(new uint[] { 116, 116, 116, 103, 103, 103, 100, 100, 100 }, Core.Vendors.NvcpColor.Encode(s));
    }

    [Theory]
    [InlineData(0, 80u)]
    [InlineData(50, 100u)]
    [InlineData(100, 120u)]
    public void Percent_round_trips(double pct, uint stored)
    {
        Assert.Equal(stored, Core.Vendors.NvcpColor.ToStoredPercent(pct));
        Assert.Equal(pct, Core.Vendors.NvcpColor.FromStoredPercent(stored));
    }

    [Fact]
    public void Gamma_is_clamped_to_nvcp_range()
    {
        Assert.Equal(30u, Core.Vendors.NvcpColor.ToStoredGamma(0.1));
        Assert.Equal(280u, Core.Vendors.NvcpColor.ToStoredGamma(9));
        Assert.Equal(1.3, Core.Vendors.NvcpColor.FromStoredGamma(130), 3);
    }
}

public class NvcpImportTests
{
    // Values captured from a real NVCP: Red channel set to 60 % / 40 % / 1.30.
    [Theory]
    [InlineData(104, 60)]
    [InlineData(96, 40)]
    [InlineData(100, 50)]
    [InlineData(120, 100)]
    [InlineData(80, 0)]
    [InlineData(200, 100)]
    public void Stored_percent_decodes_like_nvcp(int stored, double percent) => Assert.Equal(percent, NvcpImport.ToPercent(stored));

    [Fact]
    public void Stored_gamma_decodes_like_nvcp()
    {
        Assert.Equal(1.30, NvcpImport.ToGamma(130), 3);
        Assert.Equal(ChannelValues.MinGamma, NvcpImport.ToGamma(5), 3);
    }

    [Fact]
    public void Reading_real_registry_never_throws()
    {
        foreach (var e in NvcpImport.ReadAll())
        {
            Assert.InRange(e.Red.Brightness, 0, 100);
            Assert.InRange(e.Blue.Gamma, ChannelValues.MinGamma, ChannelValues.MaxGamma);
        }
    }
}

public class ColorModelTests
{
    [Fact]
    public void Hue_lerp_takes_the_short_way_round()
    {
        var a = new ColorSettings { Hue = 350 };
        var b = new ColorSettings { Hue = 10 };
        Assert.Equal(0, ColorSettings.Lerp(a, b, 0.5).Hue);
    }

    [Fact]
    public void Sanitize_clamps_garbage()
    {
        var s = new ColorSettings { Vibrance = double.NaN, Hue = -30, Red = new() { Brightness = 400, Gamma = 0 } };
        s.Sanitize();
        Assert.Equal(50, s.Vibrance);
        Assert.Equal(330, s.Hue);
        Assert.Equal(100, s.Red.Brightness);
        Assert.Equal(ChannelValues.MinGamma, s.Red.Gamma);
    }

    [Fact]
    public void Templates_are_all_valid()
    {
        foreach (var t in ColorTemplate.All)
        {
            var s = t.Create();
            var copy = s.Clone();
            copy.Sanitize();
            Assert.True(s.SameAs(copy), t.Name);
        }
    }
}

public class VendorMathTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(50, 50)]
    [InlineData(100, 100)]
    [InlineData(73, 73)]
    public void Nvidia_ex_range_maps_one_to_one(double pct, int expected)
        => Assert.Equal(expected, VendorMath.ToLevel(pct, 0, 50, 100));

    [Fact]
    public void Amd_style_range_keeps_default_at_fifty_percent()
    {
        Assert.Equal(100, VendorMath.ToLevel(50, 0, 100, 200));
        Assert.Equal(200, VendorMath.ToLevel(100, 0, 100, 200));
        Assert.Equal(0, VendorMath.ToLevel(0, 0, 100, 200));
        Assert.Equal(75, VendorMath.ToPercent(150, 0, 100, 200), 3);
    }

    [Fact]
    public void Software_matrix_is_identity_when_neutral()
    {
        var m = SoftwareColor.BuildMatrix(50, 0);
        for (int r = 0; r < 5; r++)
            for (int c = 0; c < 5; c++)
                Assert.Equal(r == c ? 1f : 0f, m[r * 5 + c], 3);
    }

    [Fact]
    public void Software_matrix_zero_vibrance_is_greyscale()
    {
        var m = SoftwareColor.BuildMatrix(0, 0);
        // Row-vector form: every output channel takes the same weights from each input row.
        for (int r = 0; r < 3; r++)
        {
            Assert.Equal(m[r * 5 + 0], m[r * 5 + 1], 4);
            Assert.Equal(m[r * 5 + 1], m[r * 5 + 2], 4);
        }
    }
}

public class SettingsTests
{
    [Fact]
    public void Sanitize_guarantees_exactly_one_default_first()
    {
        var s = new AppSettings();
        s.Profiles.Add(new Profile { Name = "Game" });
        s.Profiles.Add(new Profile { Name = "D1", IsDefault = true, Rules = [new(RuleKind.ExeName, "x.exe")] });
        s.Profiles.Add(new Profile { Name = "D2", IsDefault = true });
        s.Sanitize();
        Assert.Single(s.Profiles, p => p.IsDefault);
        Assert.True(s.Profiles[0].IsDefault);
        Assert.Empty(s.Profiles[0].Rules);
    }

    [Fact]
    public void Sanitize_creates_default_when_missing_and_fixes_duplicate_ids()
    {
        var id = Guid.NewGuid();
        var s = new AppSettings { Profiles = [new Profile { Id = id }, new Profile { Id = id }] };
        s.Sanitize();
        Assert.True(s.Profiles[0].IsDefault);
        Assert.Equal(s.Profiles.Count, s.Profiles.Select(p => p.Id).Distinct().Count());
    }

    [Fact]
    public void Settings_round_trip_through_json()
    {
        var s = new AppSettings();
        s.Sanitize();
        s.Profiles.Add(new Profile { Name = "ARC Raiders", Rules = [new(RuleKind.ExeName, "PioneerGame.exe")], Activation = ActivationMode.Running, Color = new ColorSettings { Vibrance = 80, Hue = 12 } });
        var json = System.Text.Json.JsonSerializer.Serialize(s, SettingsStore.Json);
        var back = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json, SettingsStore.Json)!;
        back.Sanitize();
        Assert.Equal(2, back.Profiles.Count);
        Assert.Equal(ActivationMode.Running, back.Profiles[1].Activation);
        Assert.Equal(80, back.Profiles[1].Color.Vibrance);
        Assert.Contains("\"Running\"", json);
    }
}

public class ShareCodeTests
{
    [Fact]
    public void Round_trip_keeps_colors_and_exe_rules_but_drops_folders()
    {
        var p = new Profile
        {
            Name = "Arc", Activation = ActivationMode.Running,
            Rules = [new(RuleKind.ExeName, "Game.exe"), new(RuleKind.Folder, @"D:\Games\Arc")],
            Color = new ColorSettings { Vibrance = 77, Hue = 5, Red = new() { Gamma = 1.3 } },
        };
        var code = ShareCodes.Encode(p);
        Assert.StartsWith("CS1:", code);
        var back = ShareCodes.Decode(code)!;
        Assert.Equal("Arc", back.Name);
        Assert.Equal(77, back.Color.Vibrance);
        Assert.Equal(1.3, back.Color.Red.Gamma, 3);
        Assert.Single(back.Rules);
        Assert.Equal(RuleKind.ExeName, back.Rules[0].Kind);
        Assert.NotEqual(p.Id, back.Id);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("hello")]
    [InlineData("CS1:!!!notbase64")]
    [InlineData("CS1:AAAA")]
    public void Garbage_is_rejected(string? code) => Assert.Null(ShareCodes.Decode(code));
}

public class DetectionTests
{
    [Fact]
    public void Vdf_parses_library_folders()
    {
        const string text = """
        "libraryfolders"
        {
            "0" { "path" "C:\\Program Files (x86)\\Steam" "apps" { "228980" "1" } }
            "1"
            {
                "path"		"D:\\SteamLibrary"
            }
        }
        """;
        var root = Vdf.Parse(text);
        var lf = (Dictionary<string, object>)root["libraryfolders"];
        Assert.Equal(@"D:\SteamLibrary", ((Dictionary<string, object>)lf["1"])["path"]);
        Assert.Equal(@"C:\Program Files (x86)\Steam", ((Dictionary<string, object>)lf["0"])["path"]);
    }

    [Fact]
    public void Exe_rules_match_case_insensitively_with_or_without_extension()
    {
        var p = new Profile { Rules = [new(RuleKind.ExeName, "pioneergame")] };
        Assert.True(RuleMatcher.Matches(p, new ProcessIdentity(1, "PioneerGame.exe", null)));
        Assert.False(RuleMatcher.Matches(p, new ProcessIdentity(1, "PioneerGame2.exe", null)));
    }

    [Fact]
    public void Folder_rules_match_by_path_prefix_not_partial_names()
    {
        var p = new Profile { Rules = [new(RuleKind.Folder, @"D:\Games\Arc")] };
        Assert.True(RuleMatcher.Matches(p, new ProcessIdentity(1, "a.exe", @"D:\Games\Arc\Bin\a.exe")));
        Assert.False(RuleMatcher.Matches(p, new ProcessIdentity(1, "a.exe", @"D:\Games\Arcade\a.exe")));
    }

    [Theory]
    [InlineData(@"C:\", false)]
    [InlineData(@"C:\Program Files", false)]
    [InlineData(@"D:\SteamLibrary\steamapps\common", false)]
    [InlineData(@"D:\SteamLibrary\steamapps\common\Arc Raiders", true)]
    public void Folder_rule_safety(string folder, bool ok) => Assert.Equal(ok, RuleSafety.IsReasonableFolder(folder));

    [Fact]
    public void Hotkey_text()
    {
        var hk = new Hotkey(Interop.Native.MOD_CONTROL | Interop.Native.MOD_ALT, 0x31);
        Assert.Equal("Ctrl + Alt + 1", hk.ToString());
    }
}

public class HotkeyTests
{
    const uint G = 0x47, H = 0x48, F9 = 0x78, A = 0x41, R = 0x52;

    [Fact]
    public void Modifiers_come_first_and_left_right_variants_merge()
    {
        var hk = new Hotkey([G, 0xA3 /* RCtrl */, 0xA0 /* LShift */]);
        Assert.Equal("Ctrl + Shift + G", hk.ToString());
        Assert.True(hk.SameAs(new Hotkey([0x11, 0x10, G])));
    }

    [Fact]
    public void Up_to_four_keys()
    {
        Assert.Equal(4, new Hotkey([0x11, 0x12, 0x10, R, G]).Keys.Count);
    }

    [Theory]
    [InlineData(new uint[] { F9 }, true)]          // safe alone
    [InlineData(new uint[] { A }, false)]          // types in chat
    [InlineData(new uint[] { 0x10, A }, false)]    // Shift+A = capital A
    [InlineData(new uint[] { 0x10, F9 }, true)]
    [InlineData(new uint[] { G, H }, true)]        // two-key chord
    [InlineData(new uint[] { 0x11, 0x10 }, false)] // modifiers only
    [InlineData(new uint[] { 0x11, 0x12, 0x10, R }, true)]
    public void Validity(uint[] keys, bool valid) => Assert.Equal(valid, new Hotkey(keys).IsValid);

    [Fact]
    public void Classic_combos_use_windows_registration_others_use_listener()
    {
        Assert.True(new Hotkey([0x11, 0x12, R]).IsClassic);
        Assert.False(new Hotkey([F9]).IsClassic);
        Assert.False(new Hotkey([0x11, G, H]).IsClassic);
        Assert.Equal(Interop.Native.MOD_CONTROL | Interop.Native.MOD_ALT, new Hotkey([0x11, 0x12, R]).ModifierFlags);
    }

    [Fact]
    public void Nvcp_monitor_names_match_windows_names()
    {
        // NVCP adds the maker; Windows doesn't.
        var m = NvcpColor.MatchByName(["MXG G24IF-20", "S24E450"], ["MXG G24IF-20", "Samsung S24E450"]);
        Assert.Equal(0, m[0]);
        Assert.Equal(1, m[1]);

        // Order doesn't matter, a third NVCP output with no Windows display is ignored.
        m = NvcpColor.MatchByName(["S24E450", "DELL U2720Q"], ["Dell U2720Q", "LG 27GL850", "Samsung S24E450"]);
        Assert.Equal(2, m[0]);
        Assert.Equal(0, m[1]);
    }

    [Fact]
    public void Nvcp_identical_or_unnamed_monitors_are_not_guessed()
    {
        // Two of the same model: names can't tell them apart (the vibrance check does that).
        var m = NvcpColor.MatchByName(["VG27AQ", "VG27AQ"], ["ASUS VG27AQ", "ASUS VG27AQ"]);
        Assert.Empty(m);
        // Missing / generic names never match.
        m = NvcpColor.MatchByName(["", "XY"], ["", "XY"]);
        Assert.Empty(m);
        // One unique, one duplicated.
        m = NvcpColor.MatchByName(["S24E450", "VG27AQ", "VG27AQ"], ["ASUS VG27AQ", "Samsung S24E450", "ASUS VG27AQ"]);
        Assert.Single(m);
        Assert.Equal(1, m[0]);
    }

    [Fact]
    public void New_settings_control_only_the_main_monitor()
    {
        var s = new AppSettings();
        s.Sanitize();
        Assert.Equal(MonitorTarget.Main, s.Default.Target);
    }

    [Fact]
    public void Older_settings_switch_to_main_monitor_once_then_keep_the_users_choice()
    {
        var s = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(
            "{\"SchemaVersion\":2,\"Profiles\":[{\"Name\":\"Default\",\"IsDefault\":true,\"Target\":\"All\"}," +
            "{\"Name\":\"A\",\"Target\":\"All\"},{\"Name\":\"B\",\"Target\":\"GameMonitor\"},{\"Name\":\"C\",\"Target\":\"Selected\",\"MonitorIds\":[\"x\"]}]}", SettingsStore.Json)!;
        s.Sanitize();
        Assert.Equal(MonitorTarget.Main, s.Default.Target);
        Assert.Equal(AppSettings.CurrentSchema, s.SchemaVersion);
        // Game/app profiles on the old "All" default follow their window; deliberate choices stay.
        Assert.Equal(MonitorTarget.GameMonitor, s.Profiles.Single(p => p.Name == "A").Target);
        Assert.Equal(MonitorTarget.GameMonitor, s.Profiles.Single(p => p.Name == "B").Target);
        Assert.Equal(MonitorTarget.Selected, s.Profiles.Single(p => p.Name == "C").Target);

        var newGame = new Profile { Name = "New" };
        Assert.Equal(MonitorTarget.GameMonitor, newGame.Target);

        // Unreleased v4 builds defaulted game/apps to Main.
        var v4 = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(
            "{\"SchemaVersion\":4,\"Profiles\":[{\"Name\":\"Default\",\"IsDefault\":true,\"Target\":\"Main\"},{\"Name\":\"A\",\"Target\":\"Main\"}]}", SettingsStore.Json)!;
        v4.Sanitize();
        Assert.Equal(MonitorTarget.Main, v4.Default.Target);
        Assert.Equal(MonitorTarget.GameMonitor, v4.Profiles.Single(p => p.Name == "A").Target);

        s.Default.Target = MonitorTarget.All;  // user picks All later
        s.Sanitize();
        Assert.Equal(MonitorTarget.All, s.Default.Target);

        s.Default.Target = MonitorTarget.GameMonitor; // meaningless for Default
        s.Sanitize();
        Assert.Equal(MonitorTarget.Main, s.Default.Target);
    }

    [Fact]
    public void Old_saved_shortcuts_still_load()
    {
        var hk = System.Text.Json.JsonSerializer.Deserialize<Hotkey>("{\"Modifiers\":7,\"Key\":82}", SettingsStore.Json)!;
        Assert.Equal("Ctrl + Alt + Shift + R", hk.ToString());
        var json = System.Text.Json.JsonSerializer.Serialize(hk, SettingsStore.Json);
        Assert.DoesNotContain("Modifiers", json);
        Assert.Contains("Keys", json);
    }
}

/// <summary>
/// Real-hardware check: writes a look to every monitor, reads it back from the driver, then
/// restores what was there. Opt-in: set CHROMASWITCH_HW_TEST=1.
/// </summary>
public class HardwareTests
{
    [Fact]
    public void Engine_applies_and_reads_back_on_real_hardware()
    {
        if (Environment.GetEnvironmentVariable("CHROMASWITCH_HW_TEST") != "1") return;

        Exception? failure = null;
        var t = new Thread(() =>
        {
            try
            {
                using var engine = new ColorEngine(Dispatcher.CurrentDispatcher) { TransitionMs = 0 };
                Assert.NotEmpty(engine.States);
                var before = engine.States.ToDictionary(s => s.Display.GdiName, s => s.Current.Clone());
                try
                {
                    // A different look per monitor, so a mix-up between monitors shows up as a readback failure.
                    var looks = engine.States.Select((st, i) => (st.Display.GdiName, look: new ColorSettings
                    {
                        Vibrance = 63,
                        Red = new() { Gamma = 1.10 + i * 0.05 }, Green = new() { Gamma = 1.10 + i * 0.05 }, Blue = new() { Gamma = 1.10 + i * 0.05 },
                    })).ToDictionary(x => x.GdiName, x => x.look, StringComparer.OrdinalIgnoreCase);
                    engine.SetTargets(looks, animate: false);
                    foreach (var st in engine.States.Where(s => !s.Display.IsHdr))
                    {
                        var look = looks[st.Display.GdiName];
                        if (ReferenceEquals(st.Vendor, engine.Nvidia) && engine.Nvcp != null)
                            Assert.True(st.NvcpGamma, $"{st.Display.Label} should be mapped to its NVIDIA Control Panel monitor");
                        if (st.NvcpGamma)
                        {
                            Assert.True(engine.Nvcp!.Matches(st.Display.GdiName, look), $"NVCP readback on {st.Display.Label}");
                            Assert.True(GammaMath.IsIdentity(GammaController.Read(st.Display.GdiName)!), "no Windows layer in NVIDIA mode");
                        }
                        else
                        {
                            var ramp = GammaController.Read(st.Display.GdiName)!;
                            Assert.True(GammaMath.MaxDifference(ramp, GammaMath.BuildRamp(look)) < 1024, "gamma readback");
                        }
                        if (st.NativeVibrance)
                            Assert.InRange(st.Vendor!.GetVibrance(st.Display.GdiName)!.Value, 61.5, 64.5);
                    }
                }
                finally
                {
                    engine.SetTargets(before, animate: false, force: true);
                }
                foreach (var st in engine.States)
                    if (st.NativeVibrance)
                        Assert.InRange(st.Vendor!.GetVibrance(st.Display.GdiName)!.Value, before[st.Display.GdiName].Vibrance - 1.5, before[st.Display.GdiName].Vibrance + 1.5);
            }
            catch (Exception ex) { failure = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (failure != null) throw new Exception("Hardware test failed", failure);
    }

    [Fact]
    public void Nvcp_mapping_without_names_matches_mapping_with_names()
    {
        if (Environment.GetEnvironmentVariable("CHROMASWITCH_HW_TEST") != "1") return;
        var nvidia = new NvidiaColor();
        if (!nvidia.Available) return;
        var nvcp = new NvcpColor();
        if (!nvcp.Available) return;

        var displays = DisplayManager.Enumerate().Where(d => nvidia.SupportsVibrance(d.GdiName)).ToList();
        var vibrance = displays.ToDictionary(d => d.GdiName, d => nvidia.GetVibranceLevel(d.GdiName));

        nvcp.Map(displays.Select(d => (d.GdiName, d.FriendlyName)).ToList(), nvidia);
        var byName = nvcp.Mapping.ToDictionary(k => k.Key, k => k.Value);
        Assert.Equal(displays.Count, byName.Count);

        // Same monitors with no names at all: like two identical models, only the vibrance nudge can tell them apart.
        nvcp.Map(displays.Select(d => (d.GdiName, "")).ToList(), nvidia);
        Assert.Equal(byName, nvcp.Mapping.ToDictionary(k => k.Key, k => k.Value));

        foreach (var d in displays) Assert.Equal(vibrance[d.GdiName], nvidia.GetVibranceLevel(d.GdiName)); // nudge undone
    }
}
