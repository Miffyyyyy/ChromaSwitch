using System.IO.Compression;
using System.Text.Json;
using ChromaSwitch.Core;

namespace ChromaSwitch.Services;

internal static class SetupBackup
{
    const string SettingsName = "settings.json";

    public static void Write(string destination, string dataDir, AppSettings settings)
    {
        var temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                using (var stream = zip.CreateEntry(SettingsName).Open())
                    JsonSerializer.Serialize(stream, settings, SettingsStore.Json);
                foreach (var p in settings.Profiles)
                {
                    var name = $"references/{p.Id:N}.png";
                    var path = Path.Combine(dataDir, name);
                    if (File.Exists(path)) zip.CreateEntryFromFile(path, name, CompressionLevel.NoCompression);
                }
            }
            File.Move(temp, destination, true);
        }
        finally { File.Delete(temp); }
    }

    // Prepare everything on the same volume before switching the data directory on next launch.
    public static void Prepare(string archive, string dataDir)
    {
        var stage = dataDir + ".restore-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(stage);
        try
        {
            using var zip = ZipFile.OpenRead(archive);
            var entry = zip.GetEntry(SettingsName);
            if (entry == null || entry.Length > 16 * 1024 * 1024)
                throw new InvalidDataException("Missing or oversized settings file.");
            AppSettings? settings;
            using (var stream = entry.Open()) settings = JsonSerializer.Deserialize<AppSettings>(stream, SettingsStore.Json);
            if (settings?.Profiles == null || !settings.Profiles.Any(p => p?.IsDefault == true) || settings.SchemaVersion > AppSettings.CurrentSchema)
                throw new InvalidDataException("Unsupported ChromaSwitch backup.");
            settings.Sanitize();
            File.WriteAllText(Path.Combine(stage, SettingsName), JsonSerializer.Serialize(settings, SettingsStore.Json));
            var names = settings.Profiles.Select(p => $"references/{p.Id:N}.png").ToHashSet(StringComparer.Ordinal);
            Directory.CreateDirectory(Path.Combine(stage, "references"));
            foreach (var image in zip.Entries)
            {
                if (image == entry) continue;
                if (!names.Remove(image.FullName) || image.Length > 256L * 1024 * 1024)
                    throw new InvalidDataException("Unexpected or oversized backup entry.");
                image.ExtractToFile(Path.Combine(stage, image.FullName));
            }
            Directory.Move(stage, dataDir + ".restore-ready");
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
    }

    public static bool Activate(string dataDir)
    {
        var ready = dataDir + ".restore-ready";
        if (!Directory.Exists(ready)) return false;
        var previous = dataDir + ".before-restore-" + Guid.NewGuid().ToString("N");
        Directory.Move(dataDir, previous);
        try { Directory.Move(ready, dataDir); }
        catch
        {
            Directory.Move(previous, dataDir);
            throw;
        }
        return true;
    }
}
