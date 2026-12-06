using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace HelaO2WhisperCue.Native;

/// <summary>Result of applying screen-capture protection to the window.</summary>
public enum CaptureProtectionResult
{
    /// <summary>Window is fully excluded from screen capture / screen share (Windows 10 2004+).</summary>
    Excluded,
    /// <summary>Exclusion unsupported; window shows as a black rectangle in captures instead.</summary>
    BlackedOut,
    /// <summary>Protection is turned off; window is visible in captures.</summary>
    Disabled,
    /// <summary>The Win32 call failed.</summary>
    Failed,
}

/// <summary>
/// Win32 helpers for the overlay window: capture exclusion (SetWindowDisplayAffinity),
/// hiding from Alt+Tab / taskbar (WS_EX_TOOLWINDOW) and global hotkeys (RegisterHotKey).
/// </summary>
public sealed class WindowStealthHelper : IDisposable
{
    private const uint WDA_NONE = 0x00000000;
    private const uint WDA_MONITOR = 0x00000001;
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;

    private const int WM_HOTKEY = 0x0312;
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_APPWINDOW = 0x00040000L;
    private const long WS_EX_TRANSPARENT = 0x00000020L;
    private const long WS_EX_LAYERED = 0x00080000L;

    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint MOD_WIN = 0x0008;
    private const uint MOD_NOREPEAT = 0x4000;

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowDisplayAffinity(IntPtr hWnd, out uint pdwAffinity);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    private readonly Window _window;
    private readonly Dictionary<int, Action> _hotkeys = new();
    private IntPtr _hwnd;
    private HwndSource? _source;
    private int _nextHotkeyId = 0x4C30;
    private bool _disposed;

    public WindowStealthHelper(Window window)
    {
        _window = window ?? throw new ArgumentNullException(nameof(window));
    }

    public bool IsAttached => _hwnd != IntPtr.Zero;

    /// <summary>Call from Window.SourceInitialized (the HWND exists from that point on).</summary>
    public void Attach()
    {
        if (IsAttached) return;
        _hwnd = new WindowInteropHelper(_window).EnsureHandle();
        _source = HwndSource.FromHwnd(_hwnd) ?? throw new InvalidOperationException("Could not obtain HwndSource for the window.");
        _source.AddHook(WndProc);
    }

    /// <summary>Exclude (or include) the window from screen capture, screen sharing and recordings.</summary>
    public CaptureProtectionResult SetExcludeFromCapture(bool exclude)
    {
        EnsureAttached();
        if (!exclude)
        {
            return SetWindowDisplayAffinity(_hwnd, WDA_NONE) ? CaptureProtectionResult.Disabled : CaptureProtectionResult.Failed;
        }

        // WDA_EXCLUDEFROMCAPTURE requires Windows 10 version 2004 (build 19041) or later.
        if (SetWindowDisplayAffinity(_hwnd, WDA_EXCLUDEFROMCAPTURE)
            && GetWindowDisplayAffinity(_hwnd, out uint actual)
            && actual == WDA_EXCLUDEFROMCAPTURE)
        {
            return CaptureProtectionResult.Excluded;
        }

        // Older Windows: fall back to WDA_MONITOR, which shows a black box instead of the content.
        return SetWindowDisplayAffinity(_hwnd, WDA_MONITOR) ? CaptureProtectionResult.BlackedOut : CaptureProtectionResult.Failed;
    }

    /// <summary>Hide the window from Alt+Tab and the taskbar by making it a tool window.</summary>
    public void SetHideFromAltTab(bool hide)
    {
        EnsureAttached();
        long ex = GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64();
        ex = hide ? (ex | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW : (ex & ~WS_EX_TOOLWINDOW) | WS_EX_APPWINDOW;
        SetWindowLongPtr(_hwnd, GWL_EXSTYLE, new IntPtr(ex));
        SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    /// <summary>
    /// Let mouse clicks pass through the window to whatever is underneath (the meeting app), so the overlay can't
    /// be clicked by accident. Hotkeys keep working, which is how the user turns it off again.
    /// </summary>
    public void SetClickThrough(bool enabled)
    {
        EnsureAttached();
        long ex = GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64();
        ex = enabled ? ex | WS_EX_TRANSPARENT | WS_EX_LAYERED : ex & ~WS_EX_TRANSPARENT;
        SetWindowLongPtr(_hwnd, GWL_EXSTYLE, new IntPtr(ex));
    }

    /// <summary>Register a system-wide hotkey. Returns false if another app already owns the combination.</summary>
    public bool RegisterGlobalHotKey(ModifierKeys modifiers, Key key, Action callback, out string error)
    {
        EnsureAttached();
        ArgumentNullException.ThrowIfNull(callback);

        uint mods = MOD_NOREPEAT;
        if (modifiers.HasFlag(ModifierKeys.Alt)) mods |= MOD_ALT;
        if (modifiers.HasFlag(ModifierKeys.Control)) mods |= MOD_CONTROL;
        if (modifiers.HasFlag(ModifierKeys.Shift)) mods |= MOD_SHIFT;
        if (modifiers.HasFlag(ModifierKeys.Windows)) mods |= MOD_WIN;

        uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        int id = _nextHotkeyId++;
        if (!RegisterHotKey(_hwnd, id, mods, vk))
        {
            error = new Win32Exception(Marshal.GetLastWin32Error()).Message;
            return false;
        }

        _hotkeys[id] = callback;
        error = string.Empty;
        return true;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && _hotkeys.TryGetValue(wParam.ToInt32(), out var action))
        {
            handled = true;
            try
            {
                action();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Hotkey handler failed: {ex}");
            }
        }
        return IntPtr.Zero;
    }

    private void EnsureAttached()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsAttached) throw new InvalidOperationException("Call Attach() from Window.SourceInitialized first.");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_hwnd != IntPtr.Zero)
        {
            foreach (int id in _hotkeys.Keys) UnregisterHotKey(_hwnd, id);
        }
        _hotkeys.Clear();
        _source?.RemoveHook(WndProc);
        _source = null;
        _hwnd = IntPtr.Zero;
    }
}
