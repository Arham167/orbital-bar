using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Taskbar.Services;

public readonly record struct SystemStatsSnapshot(
    int CpuPercent,
    double RamUsedGb,
    double RamTotalGb,
    int RamPercent,
    double DiskFreeGb,
    double DiskTotalGb,
    int GpuPercent = 0);

/// <summary>
/// Lightweight, zero-dependency system stats reader using Win32 GetSystemTimes and GlobalMemoryStatusEx.
/// </summary>
public sealed class SystemStatsService
{
    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private bool _hasPrev;
    private List<PerformanceCounter>? _gpuCounters;
    private DateTime _gpuCountersRefreshedUtc = DateTime.MinValue;

    public SystemStatsSnapshot Read()
    {
        int cpuPercent = ReadCpuPercent();
        var (ramUsedGb, ramTotalGb, ramPercent) = ReadMemory();
        var (diskFreeGb, diskTotalGb) = ReadSystemDisk();
        int gpuPercent = ReadGpuPercent();

        return new SystemStatsSnapshot(cpuPercent, ramUsedGb, ramTotalGb, ramPercent, diskFreeGb, diskTotalGb, gpuPercent);
    }

    private int ReadGpuPercent()
    {
        try
        {
            if (_gpuCounters == null || (DateTime.UtcNow - _gpuCountersRefreshedUtc).TotalSeconds > 30)
            {
                _gpuCounters?.ForEach(c => c.Dispose());
                _gpuCounters = new List<PerformanceCounter>();
                var category = new PerformanceCounterCategory("GPU Engine");
                foreach (var instance in category.GetInstanceNames())
                {
                    if (instance.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase))
                    {
                        var counter = new PerformanceCounter("GPU Engine", "Utilization Percentage", instance, readOnly: true);
                        _ = counter.NextValue();
                        _gpuCounters.Add(counter);
                    }
                }
                _gpuCountersRefreshedUtc = DateTime.UtcNow;
                return 0;
            }

            float total = 0f;
            foreach (var counter in _gpuCounters)
            {
                try { total += counter.NextValue(); } catch { }
            }
            return Math.Clamp((int)Math.Round(total), 0, 100);
        }
        catch
        {
            return 0;
        }
    }

    private int ReadCpuPercent()
    {
        if (!GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
            return 0;

        ulong idle = ToUInt64(idleFt);
        ulong kernel = ToUInt64(kernelFt);
        ulong user = ToUInt64(userFt);

        if (!_hasPrev)
        {
            _prevIdle = idle;
            _prevKernel = kernel;
            _prevUser = user;
            _hasPrev = true;
            return 0;
        }

        ulong idleDiff = idle - _prevIdle;
        ulong kernelDiff = kernel - _prevKernel;
        ulong userDiff = user - _prevUser;

        _prevIdle = idle;
        _prevKernel = kernel;
        _prevUser = user;

        ulong total = kernelDiff + userDiff;
        if (total == 0) return 0;

        double usage = (double)(total - idleDiff) / total * 100.0;
        return Math.Clamp((int)Math.Round(usage), 0, 100);
    }

    private static (double usedGb, double totalGb, int percent) ReadMemory()
    {
        var mem = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref mem))
            return (0, 0, 0);

        double totalGb = mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
        double availGb = mem.ullAvailPhys / (1024.0 * 1024.0 * 1024.0);
        double usedGb = totalGb - availGb;
        return (usedGb, totalGb, (int)mem.dwMemoryLoad);
    }

    private static (double freeGb, double totalGb) ReadSystemDisk()
    {
        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
            var drive = new DriveInfo(root);
            if (drive.IsReady)
            {
                return (
                    drive.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0),
                    drive.TotalSize / (1024.0 * 1024.0 * 1024.0)
                );
            }
        }
        catch
        {
            // Ignore transient drive errors
        }
        return (0, 0);
    }

    private static ulong ToUInt64(System.Runtime.InteropServices.ComTypes.FILETIME ft) =>
        ((ulong)(uint)ft.dwHighDateTime << 32) | (uint)ft.dwLowDateTime;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(
        out System.Runtime.InteropServices.ComTypes.FILETIME lpIdleTime,
        out System.Runtime.InteropServices.ComTypes.FILETIME lpKernelTime,
        out System.Runtime.InteropServices.ComTypes.FILETIME lpUserTime);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);
}

