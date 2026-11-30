using System.Windows.Threading;
using ChromaSwitch.Interop;
using ChromaSwitch.Services;

namespace ChromaSwitch.Detection;

/// <summary>
/// Event-driven foreground tracking (SetWinEventHook) with a slow safety poll, because
/// some fullscreen transitions don't raise EVENT_SYSTEM_FOREGROUND. Also notices when the
/// focused window moves to another monitor (dragged, Win+Shift+Arrow, a game's display setting),
/// listening only to the focused window's own process so it stays cheap.
/// </summary>
public sealed class ForegroundWatcher : IDisposable
{
    readonly Native.WinEventDelegate _proc, _moveProc; // must stay referenced
    readonly IntPtr _hook, _hook2;
    readonly DispatcherTimer _poll;
    IntPtr _last, _lastMonitor, _moveHook;
    uint _movePid;

    public event Action<IntPtr>? ForegroundChanged;
    /// <summary>The focused window is now on a different monitor.</summary>
    public event Action<IntPtr>? MonitorChanged;
    public IntPtr Current => _last;

    public ForegroundWatcher(Dispatcher dispatcher)
    {
        _proc = OnWinEvent;
        _moveProc = OnMoveEvent;
        _hook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _proc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
        _hook2 = Native.SetWinEventHook(Native.EVENT_SYSTEM_MINIMIZEEND, Native.EVENT_SYSTEM_MINIMIZEEND, IntPtr.Zero, _proc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
        if (_hook == IntPtr.Zero) Logger.Warn("SetWinEventHook failed — using polling only");
        _poll = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(1500) };
        _poll.Tick += (_, _) => { Check(Native.GetForegroundWindow()); CheckMonitor(); };
        _poll.Start();
        _last = Native.GetForegroundWindow();
        WatchMoves(_last);
    }

    /// <summary>Location changes from the focused window's process only (global ones would include every cursor move).</summary>
    void WatchMoves(IntPtr hwnd)
    {
        _lastMonitor = hwnd == IntPtr.Zero ? IntPtr.Zero : Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
        Native.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == _movePid && _moveHook != IntPtr.Zero) return;
        if (_moveHook != IntPtr.Zero) { Native.UnhookWinEvent(_moveHook); _moveHook = IntPtr.Zero; }
        _movePid = pid;
        if (pid == 0 || pid == Environment.ProcessId) return;
        _moveHook = Native.SetWinEventHook(Native.EVENT_OBJECT_LOCATIONCHANGE, Native.EVENT_OBJECT_LOCATIONCHANGE, IntPtr.Zero, _moveProc, pid, 0,
            Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS);
    }

    void OnMoveEvent(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (hwnd == _last && idObject == 0 && idChild == 0) CheckMonitor(); // OBJID_WINDOW of the focused window
    }

    void CheckMonitor()
    {
        if (_last == IntPtr.Zero) return;
        var mon = Native.MonitorFromWindow(_last, Native.MONITOR_DEFAULTTONEAREST);
        if (mon == IntPtr.Zero || mon == _lastMonitor) return;
        _lastMonitor = mon;
        MonitorChanged?.Invoke(_last);
    }

    void OnWinEvent(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        => Check(evt == Native.EVENT_SYSTEM_FOREGROUND ? hwnd : Native.GetForegroundWindow());

    void Check(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || hwnd == _last) return;
        _last = hwnd;
        WatchMoves(hwnd);
        ForegroundChanged?.Invoke(hwnd);
    }

    public void Dispose()
    {
        _poll.Stop();
        if (_hook != IntPtr.Zero) Native.UnhookWinEvent(_hook);
        if (_hook2 != IntPtr.Zero) Native.UnhookWinEvent(_hook2);
        if (_moveHook != IntPtr.Zero) Native.UnhookWinEvent(_moveHook);
    }
}

/// <summary>
/// Tracks running processes for "while running" profiles. Polls a cheap Toolhelp snapshot and
/// caches paths per pid so each process is only opened once.
/// </summary>
public sealed class ProcessWatcher : IDisposable
{
    readonly DispatcherTimer _timer;
    readonly Dictionary<uint, ProcessIdentity> _known = [];
    string _signature = "";

    public event Action? Changed;
    public bool Enabled { get => _timer.IsEnabled; set { if (value) { if (!_timer.IsEnabled) { _timer.Start(); Poll(); } } else _timer.Stop(); } }

    public IReadOnlyCollection<ProcessIdentity> Running => _known.Values;

    public ProcessWatcher(Dispatcher dispatcher)
    {
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) => Poll();
    }

    public void Poll()
    {
        try
        {
            var snap = ProcessInfo.Snapshot();
            foreach (var pid in _known.Keys.Where(p => !snap.ContainsKey(p)).ToList()) _known.Remove(pid);
            foreach (var (pid, name) in snap)
            {
                if (_known.TryGetValue(pid, out var existing) && string.Equals(existing.ExeName, name, StringComparison.OrdinalIgnoreCase)) continue;
                _known[pid] = new ProcessIdentity(pid, name, ProcessInfo.GetPath(pid));
            }
            // Only notify when the set of exe names changes.
            var sig = string.Join("|", _known.Values.Select(p => p.ExeName).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase));
            if (sig != _signature) { _signature = sig; Changed?.Invoke(); }
        }
        catch (Exception ex) { Logger.Error("Process poll failed", ex); }
    }

    public void Dispose() => _timer.Stop();
}
