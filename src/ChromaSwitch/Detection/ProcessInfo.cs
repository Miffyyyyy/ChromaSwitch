using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using ChromaSwitch.Core;
using ChromaSwitch.Interop;

namespace ChromaSwitch.Detection;

/// <summary>Identity of a running process: exe name always, full path when Windows allows it.</summary>
public sealed record ProcessIdentity(uint Pid, string ExeName, string? Path);

public static class ProcessInfo
{
    /// <summary>Full image path via PROCESS_QUERY_LIMITED_INFORMATION (works for most elevated/anti-cheat processes).</summary>
    public static string? GetPath(uint pid)
    {
        if (pid == 0 || pid == 4) return null;
        var h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            uint size = (uint)sb.Capacity;
            return Native.QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { Native.CloseHandle(h); }
    }

    /// <summary>Snapshot of all processes (pid → exe name). Needs no handles, so it sees protected processes too.</summary>
    public static Dictionary<uint, string> Snapshot()
    {
        var map = new Dictionary<uint, string>();
        var snap = Native.CreateToolhelp32Snapshot(Native.TH32CS_SNAPPROCESS, 0);
        if (snap == Native.INVALID_HANDLE_VALUE || snap == IntPtr.Zero) return map;
        try
        {
            var e = new Native.PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<Native.PROCESSENTRY32W>() };
            if (!Native.Process32FirstW(snap, ref e)) return map;
            do { map[e.th32ProcessID] = e.szExeFile; }
            while (Native.Process32NextW(snap, ref e));
        }
        finally { Native.CloseHandle(snap); }
        return map;
    }

    public static ProcessIdentity? FromPid(uint pid)
    {
        if (pid == 0) return null;
        var path = GetPath(pid);
        string? name = path != null ? System.IO.Path.GetFileName(path) : null;
        if (name == null) Snapshot().TryGetValue(pid, out name);
        return name == null ? null : new ProcessIdentity(pid, name, path);
    }

    public static ProcessIdentity? FromWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;
        Native.GetWindowThreadProcessId(hwnd, out var pid);
        return FromPid(pid);
    }
}

/// <summary>Matches processes against profile rules. Folder rules fall back to exe names found in the folder.</summary>
public static class RuleMatcher
{
    static readonly ConcurrentDictionary<string, HashSet<string>> FolderIndex = new(StringComparer.OrdinalIgnoreCase);

    public static bool Matches(Profile profile, ProcessIdentity proc)
    {
        foreach (var rule in profile.Rules)
        {
            if (rule.Kind == RuleKind.ExeName)
            {
                if (string.Equals(MatchRule.NormalizeExe(rule.Value), proc.ExeName, StringComparison.OrdinalIgnoreCase)) return true;
            }
            else
            {
                var folder = rule.Value.TrimEnd('\\', '/');
                if (proc.Path != null)
                {
                    if (proc.Path.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase)) return true;
                }
                else if (ExesIn(folder).Contains(proc.ExeName)) return true;
            }
        }
        return false;
    }

    /// <summary>Exe names inside a folder (depth-limited, cached) for when a process path can't be read.</summary>
    public static HashSet<string> ExesIn(string folder) => FolderIndex.GetOrAdd(folder, f =>
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!Directory.Exists(f)) return set;
            var opts = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 5, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            int n = 0;
            foreach (var file in Directory.EnumerateFiles(f, "*.exe", opts))
            {
                set.Add(System.IO.Path.GetFileName(file));
                if (++n > 3000) break;
            }
        }
        catch { }
        return set;
    });

    public static void InvalidateFolderCache() => FolderIndex.Clear();
}
