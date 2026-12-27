using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Taskbar.Native;

/// <summary>
/// Manages the desktop work area via SPI_SETWORKAREA so maximized windows
/// use the full screen without leaving a dead gap from the hidden native taskbar.
/// Supports multi-monitor setups and crash-persistent backup/restore.
/// </summary>
public sealed class AppBarManager : IDisposable
{
    private const uint SpiSetWorkArea = 0x002F;
    private const uint SpifSendChange = 0x0002;

    private static readonly string BackupDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OrbitalBar");
    private static readonly string BackupPath = Path.Combine(BackupDir, "workarea_backup.json");

    private List<Rect> _originalWorkAreas = new();
    private bool _hasSavedOriginal;

    public void SetFullScreenWorkArea()
    {
        if (!_hasSavedOriginal)
        {
            if (TryLoadBackup(out var backedUp) && backedUp.Count > 0)
            {
                _originalWorkAreas = backedUp;
            }
            else
            {
                _originalWorkAreas = GetMonitorWorkAreas();
                SaveBackup(_originalWorkAreas);
            }
            _hasSavedOriginal = true;
        }

        ReassertFullScreenWorkArea();
    }

    public void ReassertFullScreenWorkArea()
    {
        foreach (var mon in GetMonitorBounds())
        {
            var full = mon;
            SystemParametersInfo(SpiSetWorkArea, 0, ref full, SpifSendChange);
        }
    }

    public void RestoreWorkArea()
    {
        if (!_hasSavedOriginal) return;

        foreach (var work in _originalWorkAreas)
        {
            var r = work;
            SystemParametersInfo(SpiSetWorkArea, 0, ref r, SpifSendChange);
        }

        _hasSavedOriginal = false;
        DeleteBackup();
    }

    public void Dispose() => RestoreWorkArea();

    private static List<Rect> GetMonitorWorkAreas()
    {
        var list = new List<Rect>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMonitor, IntPtr hdcMonitor, ref Rect lprcMonitor, IntPtr dwData) =>
        {
            var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(hMonitor, ref info))
                list.Add(info.rcWork);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    private static List<Rect> GetMonitorBounds()
    {
        var list = new List<Rect>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMonitor, IntPtr hdcMonitor, ref Rect lprcMonitor, IntPtr dwData) =>
        {
            var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(hMonitor, ref info))
                list.Add(info.rcMonitor);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    private static void SaveBackup(List<Rect> rects)
    {
        try
        {
            Directory.CreateDirectory(BackupDir);
            File.WriteAllText(BackupPath, JsonSerializer.Serialize(rects));
        }
        catch { }
    }

    private static bool TryLoadBackup(out List<Rect> rects)
    {
        rects = new List<Rect>();
        try
        {
            if (!File.Exists(BackupPath)) return false;
            var loaded = JsonSerializer.Deserialize<List<Rect>>(File.ReadAllText(BackupPath));
            if (loaded is { Count: > 0 })
            {
                rects = loaded;
                return true;
            }
        }
        catch { }
        return false;
    }

    private static void DeleteBackup()
    {
        try
        {
            if (File.Exists(BackupPath)) File.Delete(BackupPath);
        }
        catch { }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect
    {
        public int left { get; set; }
        public int top { get; set; }
        public int right { get; set; }
        public int bottom { get; set; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int cbSize;
        public Rect rcMonitor;
        public Rect rcWork;
        public uint dwFlags;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref Rect lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref Rect pvParam, uint fWinIni);
}
