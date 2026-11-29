using System.Runtime.InteropServices;
using System.Text;
using ChromaSwitch.Interop;

namespace ChromaSwitch.Detection;

public sealed record RunningApp(string Title, string ExeName, string? Path, uint Pid, bool Fullscreen);

/// <summary>Lists apps that currently have a visible top-level window.</summary>
public static class RunningApps
{
    static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe", "ApplicationFrameHost.exe", "TextInputHost.exe", "ShellExperienceHost.exe", "StartMenuExperienceHost.exe",
        "SearchHost.exe", "SearchApp.exe", "LockApp.exe", "SystemSettings.exe", "dwm.exe", "ChromaSwitch.exe", "NVIDIA Share.exe",
        "nvcplui.exe", "Widgets.exe", "WidgetBoard.exe",
    };

    public static List<RunningApp> List()
    {
        var self = (uint)Environment.ProcessId;
        var byPid = new Dictionary<uint, RunningApp>();
        Native.EnumWindows((hwnd, _) =>
        {
            try
            {
                if (!IsAppWindow(hwnd)) return true;
                Native.GetWindowThreadProcessId(hwnd, out var pid);
                if (pid == self || byPid.ContainsKey(pid)) return true;
                var id = ProcessInfo.FromPid(pid);
                if (id == null || Ignored.Contains(id.ExeName)) return true;
                byPid[pid] = new RunningApp(WindowTitle(hwnd), id.ExeName, id.Path, pid, IsFullscreen(hwnd));
            }
            catch { }
            return true;
        }, IntPtr.Zero);
        return [.. byPid.Values.OrderByDescending(a => a.Fullscreen).ThenBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase)];
    }

    public static bool IsAppWindow(IntPtr hwnd)
    {
        if (!Native.IsWindowVisible(hwnd)) return false;
        if (Native.GetWindow(hwnd, Native.GW_OWNER) != IntPtr.Zero) return false;
        long ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
        if ((ex & Native.WS_EX_TOOLWINDOW) != 0) return false;
        if (Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return false;
        return Native.GetWindowTextLength(hwnd) > 0;
    }

    public static string WindowTitle(IntPtr hwnd)
    {
        int len = Native.GetWindowTextLength(hwnd);
        if (len <= 0) return "";
        var sb = new StringBuilder(len + 1);
        Native.GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    /// <summary>True when the window covers its whole monitor (exclusive or borderless fullscreen).</summary>
    public static bool IsFullscreen(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || Native.IsIconic(hwnd) || !Native.GetWindowRect(hwnd, out var r)) return false;
        var mon = Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONULL);
        if (mon == IntPtr.Zero) return false;
        var mi = new Native.MONITORINFOEX { cbSize = Marshal.SizeOf<Native.MONITORINFOEX>() };
        if (!Native.GetMonitorInfo(mon, ref mi)) return false;
        var sb = new StringBuilder(64);
        Native.GetClassName(hwnd, sb, sb.Capacity);
        var cls = sb.ToString();
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd") return false;
        return r.Left <= mi.rcMonitor.Left && r.Top <= mi.rcMonitor.Top && r.Right >= mi.rcMonitor.Right && r.Bottom >= mi.rcMonitor.Bottom;
    }
}
