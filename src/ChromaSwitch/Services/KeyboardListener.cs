using System.Diagnostics;
using System.Runtime.InteropServices;
using ChromaSwitch.Core;

namespace ChromaSwitch.Services;

/// <summary>
/// Pass-through low-level keyboard listener for shortcuts Windows can't register natively
/// (a lone F-key, two normal keys together, …). It never blocks or changes input, runs on its
/// own thread with its own message loop (so a busy UI can't make Windows drop the hook), and
/// only exists while at least one such shortcut is configured.
/// </summary>
public sealed class KeyboardListener : IDisposable
{
    const int WH_KEYBOARD_LL = 13;
    const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
    const uint WM_QUIT = 0x12;

    [StructLayout(LayoutKind.Sequential)]
    struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)]
    struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

    delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int idHook, HookProc fn, IntPtr hMod, uint threadId);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern int GetMessage(out MSG msg, IntPtr hWnd, uint min, uint max);
    [DllImport("user32.dll")] static extern bool PostThreadMessage(uint threadId, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);

    readonly object _gate = new();
    readonly List<(Hotkey hotkey, Action action)> _bindings = [];
    readonly HashSet<uint> _down = [];
    HookProc? _proc;
    Thread? _thread;
    uint _threadId;
    IntPtr _hook;

    public bool Paused { get; set; }

    public void Set(IEnumerable<(Hotkey hotkey, Action action)> bindings)
    {
        lock (_gate)
        {
            _bindings.Clear();
            _bindings.AddRange(bindings);
        }
        if (_bindings.Count > 0) Start(); else Stop();
    }

    void Start()
    {
        if (_thread != null) return;
        var ready = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            _threadId = GetCurrentThreadId();
            _proc = Callback;
            _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
            if (_hook == IntPtr.Zero) Logger.Warn($"Keyboard listener could not start (error {Marshal.GetLastWin32Error()})");
            ready.Set();
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0) { }
            if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }) { IsBackground = true, Name = "ChromaSwitch keyboard listener", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        ready.Wait(2000);
        Logger.Info("Keyboard listener started for multi-key shortcuts");
    }

    void Stop()
    {
        if (_thread == null) return;
        PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        _thread.Join(1000);
        _thread = null;
        lock (_gate) _down.Clear();
    }

    IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        // Keep this fast: Windows silently removes slow low-level hooks.
        if (nCode >= 0)
        {
            try
            {
                // Synthetic input is accepted on purpose: Stream Deck, macro keyboards and AutoHotkey send it.
                var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                uint vk = Hotkey.NormalizeKey(info.vkCode);
                int msg = wParam.ToInt32();
                if (msg is WM_KEYDOWN or WM_SYSKEYDOWN) OnDown(vk);
                else if (msg is WM_KEYUP or WM_SYSKEYUP) lock (_gate) _down.Remove(vk);
            }
            catch { /* never let an exception escape into the hook chain */ }
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    void OnDown(uint vk)
    {
        Action? fire = null;
        lock (_gate)
        {
            if (!_down.Add(vk)) return; // auto-repeat
            // Drop keys whose key-up we missed (e.g. released while a secure desktop was up).
            _down.RemoveWhere(k => k != vk && !IsPhysicallyDown(k));
            if (Paused) return;
            foreach (var (hotkey, action) in _bindings)
            {
                var keys = hotkey.Keys;
                if (keys.Count == _down.Count && keys.Contains(vk) && keys.All(_down.Contains)) { fire = action; break; }
            }
        }
        fire?.Invoke();
    }

    static bool IsPhysicallyDown(uint vk) => vk switch
    {
        Hotkey.VK_LWIN => (GetAsyncKeyState(0x5B) & 0x8000) != 0 || (GetAsyncKeyState(0x5C) & 0x8000) != 0,
        _ => (GetAsyncKeyState((int)vk) & 0x8000) != 0,
    };

    public void Dispose() => Stop();
}
