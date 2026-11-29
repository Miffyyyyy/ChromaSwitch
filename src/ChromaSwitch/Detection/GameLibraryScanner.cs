using System.Text.Json;
using ChromaSwitch.Services;
using Microsoft.Win32;

namespace ChromaSwitch.Detection;

public sealed record InstalledGame(string Name, string InstallDir, string? ExePath, string Source);

/// <summary>Finds installed games from Steam, Epic, GOG, Ubisoft, Xbox and common publishers' uninstall entries.</summary>
public static class GameLibraryScanner
{
    public static List<InstalledGame> Scan()
    {
        var all = new List<InstalledGame>();
        void Run(string name, Func<IEnumerable<InstalledGame>> f)
        {
            try { all.AddRange(f()); }
            catch (Exception ex) { Logger.Error($"{name} scan failed", ex); }
        }
        Run("Steam", ScanSteam);
        Run("Epic", ScanEpic);
        Run("GOG", ScanGog);
        Run("Ubisoft", ScanUbisoft);
        Run("Xbox", ScanXbox);
        Run("Uninstall", ScanUninstall);

        // De-duplicate by install folder, first source wins.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<InstalledGame>();
        foreach (var g in all)
        {
            if (string.IsNullOrWhiteSpace(g.InstallDir) || !Directory.Exists(g.InstallDir)) continue;
            if (!seen.Add(g.InstallDir.TrimEnd('\\'))) continue;
            result.Add(g);
        }
        Logger.Info($"Library scan found {result.Count} games");
        return [.. result.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    // ───────────── Steam ─────────────
    static IEnumerable<InstalledGame> ScanSteam()
    {
        var steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string
                    ?? Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string;
        if (string.IsNullOrEmpty(steam)) yield break;
        steam = steam.Replace('/', '\\');

        var libraries = new List<string> { steam };
        var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf))
        {
            var root = Vdf.Parse(File.ReadAllText(vdf));
            if (root.TryGetValue("libraryfolders", out var lf) && lf is Dictionary<string, object> folders)
                foreach (var entry in folders.Values)
                    if (entry is Dictionary<string, object> e && e.TryGetValue("path", out var p) && p is string s)
                        libraries.Add(s.Replace(@"\\", @"\"));
        }

        foreach (var lib in libraries.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var apps = Path.Combine(lib, "steamapps");
            if (!Directory.Exists(apps)) continue;
            foreach (var acf in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
            {
                Dictionary<string, object>? state = null;
                try { state = Vdf.Parse(File.ReadAllText(acf)).GetValueOrDefault("AppState") as Dictionary<string, object>; } catch { }
                if (state == null) continue;
                var name = state.GetValueOrDefault("name") as string;
                var dir = state.GetValueOrDefault("installdir") as string;
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(dir)) continue;
                if (name.Contains("Redistributable", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Proton", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("Steam Linux Runtime", StringComparison.OrdinalIgnoreCase) || name.Contains("Steamworks", StringComparison.OrdinalIgnoreCase))
                    continue;
                var full = Path.Combine(apps, "common", dir);
                yield return new InstalledGame(name, full, null, "Steam");
            }
        }
    }

    // ───────────── Epic ─────────────
    static IEnumerable<InstalledGame> ScanEpic()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "Data", "Manifests");
        if (!Directory.Exists(dir)) yield break;
        foreach (var file in Directory.EnumerateFiles(dir, "*.item"))
        {
            InstalledGame? game = null;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                var r = doc.RootElement;
                string? Str(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                if (r.TryGetProperty("bIsIncompleteInstall", out var inc) && inc.ValueKind == JsonValueKind.True) continue;
                bool isGame = true;
                if (r.TryGetProperty("AppCategories", out var cats) && cats.ValueKind == JsonValueKind.Array)
                    isGame = cats.EnumerateArray().Any(c => string.Equals(c.GetString(), "games", StringComparison.OrdinalIgnoreCase));
                var loc = Str("InstallLocation");
                var name = Str("DisplayName");
                if (!isGame || string.IsNullOrEmpty(loc) || string.IsNullOrEmpty(name)) continue;
                var launch = Str("LaunchExecutable");
                string? exe = string.IsNullOrEmpty(launch) ? null : Path.Combine(loc, launch);
                game = new InstalledGame(name, loc, exe != null && File.Exists(exe) ? exe : null, "Epic");
            }
            catch { }
            if (game != null) yield return game;
        }
    }

    // ───────────── GOG ─────────────
    static IEnumerable<InstalledGame> ScanGog()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games");
        if (key == null) yield break;
        foreach (var id in key.GetSubKeyNames())
        {
            using var g = key.OpenSubKey(id);
            var name = g?.GetValue("gameName") as string;
            var path = g?.GetValue("path") as string;
            var exe = g?.GetValue("exe") as string;
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(path)) continue;
            yield return new InstalledGame(name, path, exe != null && File.Exists(exe) ? exe : null, "GOG");
        }
    }

    // ───────────── Ubisoft ─────────────
    static IEnumerable<InstalledGame> ScanUbisoft()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs");
        if (key == null) yield break;
        foreach (var id in key.GetSubKeyNames())
        {
            using var g = key.OpenSubKey(id);
            var dir = (g?.GetValue("InstallDir") as string)?.Replace('/', '\\').TrimEnd('\\');
            if (string.IsNullOrEmpty(dir)) continue;
            yield return new InstalledGame(Path.GetFileName(dir), dir, null, "Ubisoft");
        }
    }

    // ───────────── Xbox / Game Pass ─────────────
    static IEnumerable<InstalledGame> ScanXbox()
    {
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
            var root = Path.Combine(drive.RootDirectory.FullName, "XboxGames");
            if (!Directory.Exists(root)) continue;
            string[] dirs;
            try { dirs = Directory.GetDirectories(root); } catch { continue; }
            foreach (var d in dirs)
            {
                if (Path.GetFileName(d).Equals("GameSave", StringComparison.OrdinalIgnoreCase)) continue;
                var content = Path.Combine(d, "Content");
                yield return new InstalledGame(Path.GetFileName(d), Directory.Exists(content) ? content : d, null, "Xbox");
            }
        }
    }

    // ───────────── Known publishers via uninstall entries (Riot, Battle.net, EA, Rockstar…) ─────────────
    static readonly string[] Publishers =
    [
        "Riot Games", "Blizzard Entertainment", "Electronic Arts", "Rockstar Games", "Activision", "Bungie", "miHoYo", "HoYoverse",
        "COGNOSPHERE", "Wargaming", "Embark Studios", "Grinding Gear Games", "Bethesda", "Square Enix", "Mojang", "Kuro Games", "NetEase",
    ];

    static IEnumerable<InstalledGame> ScanUninstall()
    {
        var roots = new[]
        {
            (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
        };
        foreach (var (hive, path) in roots)
        {
            using var key = hive.OpenSubKey(path);
            if (key == null) continue;
            foreach (var sub in key.GetSubKeyNames())
            {
                using var k = key.OpenSubKey(sub);
                var publisher = k?.GetValue("Publisher") as string;
                var name = k?.GetValue("DisplayName") as string;
                var loc = (k?.GetValue("InstallLocation") as string)?.Trim('"').TrimEnd('\\');
                if (string.IsNullOrEmpty(publisher) || string.IsNullOrEmpty(name) || string.IsNullOrEmpty(loc)) continue;
                if (!Publishers.Any(p => publisher.Contains(p, StringComparison.OrdinalIgnoreCase))) continue;
                if (name.Contains("Launcher", StringComparison.OrdinalIgnoreCase) || name.Contains("Vanguard", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Battle.net", StringComparison.OrdinalIgnoreCase) || name.Contains("EA app", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Redistributable", StringComparison.OrdinalIgnoreCase))
                    continue;
                yield return new InstalledGame(name, loc, null, publisher);
            }
        }
    }

    // ───────────── main exe heuristics ─────────────
    static readonly string[] BadNameParts =
    [
        "crash", "report", "unins", "setup", "redist", "vcredist", "vc_redist", "dxsetup", "dotnet", "install", "prereq", "helper",
        "service", "easyanticheat", "eac_", "battleye", "beservice", "unitycrashhandler", "cefprocess", "webhelper", "updater",
        "patch", "touchup", "cleanup", "uploader", "diagnostic", "dxwebsetup", "physx", "oalinst", "registration", "bugsplat", "x86",
    ];
    static readonly string[] BadDirParts =
    [
        "redist", "_commonredist", "\\support", "installer", "directx", "easyanticheat", "battleye", "\\tools", "thirdparty", "\\engine\\binaries\\",
        "prereq", "\\__installer", "vcredist",
    ];

    /// <summary>Best guess of the process that actually runs when the game is played.</summary>
    public static string? GuessMainExe(string installDir, string gameName)
    {
        try
        {
            if (!Directory.Exists(installDir)) return null;
            var opts = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            var norm = Normalize(gameName);
            var normDir = Normalize(Path.GetFileName(installDir.TrimEnd('\\')));
            string? best = null;
            double bestScore = double.MinValue;
            int n = 0;
            foreach (var file in Directory.EnumerateFiles(installDir, "*.exe", opts))
            {
                if (++n > 2000) break;
                var fname = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
                var lowerPath = file.ToLowerInvariant();
                if (BadNameParts.Any(fname.Contains)) continue;
                double score = 0;
                if (fname.EndsWith("-win64-shipping") || fname.EndsWith("-wingdk-shipping")) score += 100;
                if (BadDirParts.Any(lowerPath.Contains)) score -= 60;
                var nf = Normalize(fname.Replace("-win64-shipping", "").Replace("-wingdk-shipping", ""));
                if (nf.Length > 2 && (norm.Contains(nf) || nf.Contains(norm) || normDir.Contains(nf) || nf.Contains(normDir))) score += 40;
                if (fname.Contains("launcher")) score -= 25;
                try { score += Math.Min(30, new FileInfo(file).Length / 10_000_000.0); } catch { }
                score -= (file.Count(c => c == '\\') - installDir.Count(c => c == '\\')) * 2; // prefer shallow
                if (score > bestScore) { bestScore = score; best = file; }
            }
            return best;
        }
        catch { return null; }
    }

    static string Normalize(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
}

/// <summary>Minimal Valve KeyValues (VDF) parser — enough for libraryfolders.vdf and appmanifest files.</summary>
internal static class Vdf
{
    public static Dictionary<string, object> Parse(string text)
    {
        int i = 0;
        return ParseObject(text, ref i);
    }

    static Dictionary<string, object> ParseObject(string t, ref int i)
    {
        var obj = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        while (true)
        {
            var key = Next(t, ref i);
            if (key == null || key == "}") return obj;
            var val = Next(t, ref i);
            if (val == null) return obj;
            if (val == "{") obj[key] = ParseObject(t, ref i);
            else obj[key] = val;
        }
    }

    static string? Next(string t, ref int i)
    {
        while (i < t.Length)
        {
            char c = t[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '/' && i + 1 < t.Length && t[i + 1] == '/') { while (i < t.Length && t[i] != '\n') i++; continue; }
            if (c == '{' || c == '}') { i++; return c.ToString(); }
            if (c == '"')
            {
                i++;
                var sb = new System.Text.StringBuilder();
                while (i < t.Length && t[i] != '"')
                {
                    if (t[i] == '\\' && i + 1 < t.Length) { sb.Append(t[i + 1] == '\\' ? '\\' : t[i + 1]); i += 2; continue; }
                    sb.Append(t[i++]);
                }
                i++;
                return sb.ToString();
            }
            int start = i;
            while (i < t.Length && !char.IsWhiteSpace(t[i]) && t[i] != '{' && t[i] != '}' && t[i] != '"') i++;
            return t[start..i];
        }
        return null;
    }
}
