using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Taskbar.Services;

public sealed record TrayIconInfo(
    IntPtr OwnerHwnd,
    uint CallbackMessage,
    uint IconId,
    string Tooltip,
    IntPtr HIcon);

/// <summary>
/// Enumerates Windows system tray icons from explorer.exe's ToolbarWindow32
/// and forwards mouse click/double-click/context-menu events to the owning window.
/// </summary>
public static class SystemTrayService
{
    private const uint WmUser = 0x0400;
    private const uint TbButtonCount = WmUser + 24;
    private const uint TbGetButton = WmUser + 23;
    private const uint ProcessVmOperation = 0x0008;
    private const uint ProcessVmRead = 0x0010;
    private const uint MemCommit = 0x1000;
    private const uint MemReserve = 0x2000;
    private const uint MemRelease = 0x8000;
    private const uint PageReadWrite = 0x04;

    public const uint WmLButtonDown = 0x0201;
    public const uint WmLButtonUp = 0x0202;
    public const uint WmLButtonDblClk = 0x0203;
    public const uint WmRButtonDown = 0x0204;
    public const uint WmRButtonUp = 0x0205;

    public static IReadOnlyList<TrayIconInfo> GetTrayIcons()
    {
        var result = new List<TrayIconInfo>();
        foreach (var toolbar in FindTrayToolbars())
        {
            ReadToolbarIcons(toolbar, result);
        }
        return result;
    }

    public static void SendTrayClick(TrayIconInfo icon, uint mouseMessage)
    {
        if (icon.OwnerHwnd == IntPtr.Zero || icon.CallbackMessage == 0) return;
        PostMessage(icon.OwnerHwnd, icon.CallbackMessage, (IntPtr)icon.IconId, (IntPtr)mouseMessage);
    }

    private static List<IntPtr> FindTrayToolbars()
    {
        var toolbars = new List<IntPtr>();
        var shellTray = FindWindow("Shell_TrayWnd", null);
        if (shellTray != IntPtr.Zero)
        {
            var trayNotify = FindWindowEx(shellTray, IntPtr.Zero, "TrayNotifyWnd", null);
            if (trayNotify != IntPtr.Zero)
            {
                var sysPager = FindWindowEx(trayNotify, IntPtr.Zero, "SysPager", null);
                var tb = sysPager != IntPtr.Zero
                    ? FindWindowEx(sysPager, IntPtr.Zero, "ToolbarWindow32", null)
                    : FindWindowEx(trayNotify, IntPtr.Zero, "ToolbarWindow32", null);
                if (tb != IntPtr.Zero) toolbars.Add(tb);
            }
        }

        var overflow = FindWindow("NotifyIconOverflowWindow", null);
        if (overflow != IntPtr.Zero)
        {
            var tb = FindWindowEx(overflow, IntPtr.Zero, "ToolbarWindow32", null);
            if (tb != IntPtr.Zero) toolbars.Add(tb);
        }

        return toolbars;
    }

    private static void ReadToolbarIcons(IntPtr toolbarHwnd, List<TrayIconInfo> output)
    {
        GetWindowThreadProcessId(toolbarHwnd, out uint pid);
        if (pid == 0) return;

        IntPtr hProc = OpenProcess(ProcessVmOperation | ProcessVmRead, false, pid);
        if (hProc == IntPtr.Zero) return;

        int tbSize = Marshal.SizeOf<TbButton64>();
        IntPtr remoteBuf = VirtualAllocEx(hProc, IntPtr.Zero, (UIntPtr)tbSize, MemCommit | MemReserve, PageReadWrite);
        if (remoteBuf == IntPtr.Zero)
        {
            CloseHandle(hProc);
            return;
        }

        try
        {
            int count = (int)SendMessage(toolbarHwnd, TbButtonCount, IntPtr.Zero, IntPtr.Zero);
            for (int i = 0; i < count; i++)
            {
                if (SendMessage(toolbarHwnd, TbGetButton, (IntPtr)i, remoteBuf) == IntPtr.Zero)
                    continue;

                var btn = ReadStruct<TbButton64>(hProc, remoteBuf);
                if (btn.dwData == IntPtr.Zero) continue;

                var trayData = ReadStruct<TrayData>(hProc, btn.dwData);
                if (trayData.hwnd == IntPtr.Zero) continue;

                string tooltip = ReadUnicodeString(hProc, btn.iString, 128);
                string firstLine = tooltip.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
                if (IsBuiltInSystemIcon(firstLine)) continue;

                // Deduplicate by OwnerHwnd + IconId
                if (output.Exists(x => x.OwnerHwnd == trayData.hwnd && x.IconId == trayData.uID))
                    continue;

                output.Add(new TrayIconInfo(trayData.hwnd, trayData.uCallbackMessage, trayData.uID, firstLine, trayData.hIcon));
            }
        }
        finally
        {
            VirtualFreeEx(hProc, remoteBuf, UIntPtr.Zero, MemRelease);
            CloseHandle(hProc);
        }
    }

    private static bool IsBuiltInSystemIcon(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return true;
        return title.StartsWith("Battery status", StringComparison.OrdinalIgnoreCase)
            || title.StartsWith("Windows Security", StringComparison.OrdinalIgnoreCase)
            || title.StartsWith("Your device is at risk", StringComparison.OrdinalIgnoreCase)
            || title.Contains("Internet access", StringComparison.OrdinalIgnoreCase)
            || title.Contains("No internet", StringComparison.OrdinalIgnoreCase)
            || title.StartsWith("Speakers", StringComparison.OrdinalIgnoreCase)
            || title.StartsWith("Realtek", StringComparison.OrdinalIgnoreCase)
            || title.Equals("Task Manager", StringComparison.OrdinalIgnoreCase);
    }

    private static T ReadStruct<T>(IntPtr hProc, IntPtr remoteAddr) where T : struct
    {
        int size = Marshal.SizeOf<T>();
        byte[] buf = new byte[size];
        ReadProcessMemory(hProc, remoteAddr, buf, (UIntPtr)size, out _);
        GCHandle handle = GCHandle.Alloc(buf, GCHandleType.Pinned);
        try
        {
            return Marshal.PtrToStructure<T>(handle.AddrOfPinnedObject());
        }
        finally
        {
            handle.Free();
        }
    }

    private static string ReadUnicodeString(IntPtr hProc, IntPtr remoteAddr, int maxChars)
    {
        if (remoteAddr == IntPtr.Zero) return string.Empty;
        byte[] buf = new byte[maxChars * 2];
        if (!ReadProcessMemory(hProc, remoteAddr, buf, (UIntPtr)buf.Length, out _))
            return string.Empty;

        string s = System.Text.Encoding.Unicode.GetString(buf);
        int nullIdx = s.IndexOf('\0');
        return nullIdx >= 0 ? s[..nullIdx] : s;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TbButton64
    {
        public int iBitmap;
        public int idCommand;
        public byte fsState;
        public byte fsStyle;
        private readonly byte bReserved0;
        private readonly byte bReserved1;
        private readonly byte bReserved2;
        private readonly byte bReserved3;
        private readonly byte bReserved4;
        private readonly byte bReserved5;
        public IntPtr dwData;
        public IntPtr iString;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrayData
    {
        public IntPtr hwnd;
        public uint uID;
        public uint uCallbackMessage;
        public uint reserved0;
        public uint reserved1;
        public IntPtr hIcon;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string lpszClass, string? lpszWindow);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr lpAddress, UIntPtr dwSize, uint flAllocationType, uint flProtect);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool VirtualFreeEx(IntPtr hProcess, IntPtr lpAddress, UIntPtr dwSize, uint dwFreeType);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, [Out] byte[] lpBuffer, UIntPtr nSize, out UIntPtr lpNumberOfBytesRead);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}

