using System.Text;

namespace ChromaSwitch.Services;

/// <summary>Tiny thread-safe file logger. Logs live in the data folder and are pruned after 7 days.</summary>
public static class Logger
{
    static readonly object Gate = new();
    static string? _dir;
    static readonly Queue<string> Recent = new();

    public static string? LogDirectory => _dir;

    public static void Initialize(string dataDir)
    {
        try
        {
            _dir = Path.Combine(dataDir, "logs");
            Directory.CreateDirectory(_dir);
            foreach (var f in Directory.EnumerateFiles(_dir, "*.log"))
            {
                try { if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-7)) File.Delete(f); } catch { }
            }
        }
        catch { _dir = null; }
    }

    public static string CurrentFile => _dir == null ? "" : Path.Combine(_dir, $"chromaswitch-{DateTime.Now:yyyy-MM-dd}.log");

    public static void Info(string message) => Write("INFO ", message);
    public static void Warn(string message) => Write("WARN ", message);
    public static void Error(string message, Exception? ex = null) => Write("ERROR", ex == null ? message : $"{message}: {ex}");

    /// <summary>Last ~200 lines, used by "Copy diagnostics".</summary>
    public static string[] RecentLines() { lock (Gate) return [.. Recent]; }

    static void Write(string level, string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} {level} {message}";
        lock (Gate)
        {
            Recent.Enqueue(line);
            while (Recent.Count > 200) Recent.Dequeue();
            System.Diagnostics.Debug.WriteLine(line);
            if (_dir == null) return;
            try { File.AppendAllText(CurrentFile, line + Environment.NewLine, Encoding.UTF8); } catch { }
        }
    }
}
