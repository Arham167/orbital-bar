using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Taskbar.Native;

/// <summary>
/// Suppresses the native Windows 10/11 brightness/volume OSD flyout (NativeHWNDHost + DirectUIHWND)
/// by hiding it as soon as Windows shows it. Needed for brightness keys because laptop Fn+Brightness
/// keys are handled at the ACPI/HID level and bypass WH_KEYBOARD_LL.
/// </summary>
public sealed class NativeOsdSuppressor : IDisposable
{
    private const uint EventObjectCreate = 0x8000;
    private const uint EventObjectShow = 0x8002;
    private const uint EventObjectLocationChange = 0x800B;
    private const uint WineventOutOfContext = 0x0000;
    private const int ObjidWindow = 0;
    private const int SwHide = 0;
    private const int GwlExStyle = -20;
    private const int WsExLayered = 0x00080000;
    private const int WsExToolWindow = 0x00000080;
    private const uint LwaAlpha = 0x00000002;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpHideWindow = 0x0080;

    private delegate void WinEventDelegate(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime);

    private readonly WinEventDelegate _proc;
    private readonly StringBuilder _classNameBuffer = new(64);
    private IntPtr _hook;

    public event Action? OnNativeOsdSuppressed;

    public NativeOsdSuppressor()
    {
        _proc = OnWinEvent;
        // Scope the WinEvent hook to explorer.exe (which owns NativeHWNDHost) so we never
        // intercept or stall window creation/rendering in other processes like Taskmgr.exe.
        uint explorerPid = 0;
        IntPtr tray = FindWindow("Shell_TrayWnd", null);
        if (tray != IntPtr.Zero)
        {
            GetWindowThreadProcessId(tray, out explorerPid);
        }

        _hook = SetWinEventHook(
            EventObjectCreate,
            EventObjectShow,
            IntPtr.Zero,
            _proc,
            explorerPid,
            0,
            WineventOutOfContext);

        HideNow();
    }

    public static void HideNow()
    {
        IntPtr hwnd = IntPtr.Zero;
        while ((hwnd = FindWindowEx(IntPtr.Zero, hwnd, "NativeHWNDHost", null)) != IntPtr.Zero)
        {
            if (FindWindowEx(hwnd, IntPtr.Zero, "DirectUIHWND", null) != IntPtr.Zero)
            {
                Suppress(hwnd);
            }
        }
    }

    private void OnWinEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (idObject != ObjidWindow || idChild != 0 || hwnd == IntPtr.Zero) return;
        if (eventType != EventObjectCreate && eventType != EventObjectShow)
        {
            return;
        }

        _classNameBuffer.Clear();
        if (GetClassName(hwnd, _classNameBuffer, _classNameBuffer.Capacity) == 0) return;

        if (_classNameBuffer.Length == "NativeHWNDHost".Length &&
            _classNameBuffer.ToString() == "NativeHWNDHost" &&
            FindWindowEx(hwnd, IntPtr.Zero, "DirectUIHWND", null) != IntPtr.Zero)
        {
            Suppress(hwnd);
            OnNativeOsdSuppressed?.Invoke();
        }
    }

    private static void Suppress(IntPtr hwnd)
    {
        int exStyle = GetWindowLong(hwnd, GwlExStyle);
        int desiredStyle = exStyle | WsExLayered | WsExToolWindow;
        if (exStyle != desiredStyle)
        {
            SetWindowLong(hwnd, GwlExStyle, desiredStyle);
        }
        SetLayeredWindowAttributes(hwnd, 0, 0, LwaAlpha);
        // Move off-screen and hide in one call so even if Windows re-shows it without repositioning, it stays invisible.
        SetWindowPos(hwnd, IntPtr.Zero, -32000, -32000, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpHideWindow);
        ShowWindow(hwnd, SwHide);
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero)
        {
            UnhookWinEvent(_hook);
            _hook = IntPtr.Zero;
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(
        uint eventMin,
        uint eventMax,
        IntPtr hmodWinEventProc,
        WinEventDelegate lpfnWinEventProc,
        uint idProcess,
        uint idThread,
        uint dwFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string lpszClass, string? lpszWindow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
}

