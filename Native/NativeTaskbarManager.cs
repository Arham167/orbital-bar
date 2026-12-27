using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;

namespace Taskbar.Native;

/// <summary>
/// Manages hiding and restoring the native Windows taskbar (Shell_TrayWnd &amp; Shell_SecondaryTrayWnd)
/// with a lightweight watchdog to prevent explorer.exe from resurrecting it unexpectedly.
/// </summary>
public sealed class NativeTaskbarManager : IDisposable
{
    private const int SwHide = 0;
    private const int SwShow = 5;

    private readonly DispatcherTimer _watchdogTimer;
    private bool _isHidden;
    private bool _disposed;

    public NativeTaskbarManager()
    {
        _watchdogTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _watchdogTimer.Tick += (_, _) => EnforceHidden();
    }

    public void HideAndWatch()
    {
        _isHidden = true;
        EnforceHidden();
        _watchdogTimer.Start();
    }

    public void Restore()
    {
        _isHidden = false;
        _watchdogTimer.Stop();
        RestoreAll();
    }

    /// <summary>
    /// Unconditionally shows all native Windows taskbar windows (used by both normal shutdown and crash watchdog).
    /// </summary>
    public static void RestoreAll()
    {
        foreach (var hwnd in FindAllTaskbarWindows())
        {
            ShowWindow(hwnd, SwShow);
        }
    }

    public void EnforceHidden()
    {
        if (!_isHidden) return;

        foreach (var hwnd in FindAllTaskbarWindows())
        {
            if (IsWindowVisible(hwnd))
            {
                ShowWindow(hwnd, SwHide);
            }
        }
    }

    private static List<IntPtr> FindAllTaskbarWindows()
    {
        var handles = new List<IntPtr>();

        var primary = FindWindow("Shell_TrayWnd", null);
        if (primary != IntPtr.Zero)
        {
            handles.Add(primary);
        }

        EnumWindows((hwnd, _) =>
        {
            var sb = new StringBuilder(64);
            if (GetClassName(hwnd, sb, sb.Capacity) > 0 &&
                sb.ToString() == "Shell_SecondaryTrayWnd")
            {
                handles.Add(hwnd);
            }
            return true;
        }, IntPtr.Zero);

        return handles;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Restore();
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);
}

