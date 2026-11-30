using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Threading;
using ChromaSwitch.Core;

namespace ChromaSwitch.Services;

/// <summary>
/// Loads and saves settings as JSON with atomic writes, a rolling backup and corruption recovery.
/// Portable mode: put an empty file named "portable" next to ChromaSwitch.exe to keep data beside it.
/// </summary>
public sealed class SettingsStore
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    readonly DispatcherTimer _debounce;
    public string DataDir { get; }
    public string FilePath => Path.Combine(DataDir, "settings.json");
    public bool IsPortable { get; }
    public AppSettings Settings { get; private set; } = new();
    public bool WasFirstRun { get; private set; }

    public SettingsStore(Dispatcher dispatcher)
    {
        var exeDir = AppContext.BaseDirectory;
        IsPortable = File.Exists(Path.Combine(exeDir, "portable")) || File.Exists(Path.Combine(exeDir, "portable.txt"));
        DataDir = IsPortable
            ? Path.Combine(exeDir, "Data")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChromaSwitch");
        Directory.CreateDirectory(DataDir);
        _debounce = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(600) };
        _debounce.Tick += (_, _) => { _debounce.Stop(); SaveNow(); };
    }

    public void Load()
    {
        AppSettings? loaded = null;
        if (File.Exists(FilePath))
        {
            loaded = TryRead(FilePath);
            if (loaded == null)
            {
                var corrupt = Path.Combine(DataDir, $"settings.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}.json");
                try { File.Copy(FilePath, corrupt, true); } catch { }
                Logger.Warn($"settings.json was unreadable — saved a copy to {corrupt}, trying backup");
                loaded = TryRead(FilePath + ".bak");
            }
        }
        WasFirstRun = loaded == null || !loaded.FirstRunCompleted;
        Settings = loaded ?? new AppSettings();
        Settings.Sanitize();
        // Persist right away: fills in anything generated while loading (profile ids that reference
        // images are keyed by, migrated shortcuts) so it stays stable across restarts.
        if (loaded != null) SaveNow();
    }

    static AppSettings? TryRead(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json);
        }
        catch (Exception ex)
        {
            Logger.Error($"Failed to read {Path.GetFileName(path)}", ex);
            return null;
        }
    }

    /// <summary>Queues a save (coalesces rapid changes such as slider drags).</summary>
    public void Save() { _debounce.Stop(); _debounce.Start(); }

    public void SaveNow()
    {
        try
        {
            Settings.Sanitize();
            var json = JsonSerializer.Serialize(Settings, Json);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, json);
            if (File.Exists(FilePath)) File.Replace(tmp, FilePath, FilePath + ".bak", ignoreMetadataErrors: true);
            else File.Move(tmp, FilePath);
        }
        catch (Exception ex)
        {
            Logger.Error("Saving settings failed", ex);
        }
    }

    public void Flush()
    {
        if (_debounce.IsEnabled) { _debounce.Stop(); SaveNow(); }
    }
}
