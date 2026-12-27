using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Taskbar.Services;

public enum PowerModeKind
{
    PowerSaver,
    Balanced,
    HighPerformance
}

public readonly record struct BatterySnapshot(int Percent, bool IsCharging, bool HasBattery);

public readonly record struct BatteryDetailSnapshot(
    int Percent,
    bool IsCharging,
    bool HasBattery,
    bool IsBatterySaver,
    string TimeRemainingText,
    PowerModeKind ActiveMode);

public static class BatteryService
{
    private const string GuidPowerSaver = "a1841308-3541-4fab-bc81-f71556f20b4a";
    private const string GuidBalanced = "381b4222-f694-41f0-9685-ff5bb260df2e";
    private const string GuidHighPerf = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";

    public static BatterySnapshot Read()
    {
        if (!GetSystemPowerStatus(out var s))
            return new BatterySnapshot(100, false, false);

        bool hasBattery = (s.BatteryFlag & 128) == 0; // 128 = No system battery
        int percent = s.BatteryLifePercent <= 100 ? s.BatteryLifePercent : 100;
        bool isCharging = s.ACLineStatus == 1;
        return new BatterySnapshot(percent, isCharging, hasBattery);
    }

    public static Task<BatteryDetailSnapshot> GetDetailsAsync()
    {
        return Task.Run(() =>
        {
            if (!GetSystemPowerStatus(out var s))
                return new BatteryDetailSnapshot(100, false, false, false, "AC Power", PowerModeKind.Balanced);

            bool hasBattery = (s.BatteryFlag & 128) == 0;
            int percent = s.BatteryLifePercent <= 100 ? s.BatteryLifePercent : 100;
            bool isCharging = s.ACLineStatus == 1;
            bool saver = (s.SystemStatusFlag & 1) != 0;

            string timeText;
            if (!hasBattery)
                timeText = "Desktop (AC)";
            else if (isCharging)
                timeText = percent >= 100 ? "Fully charged" : "Plugged in, charging";
            else if (s.BatteryLifeTime > 0)
            {
                var ts = TimeSpan.FromSeconds(s.BatteryLifeTime);
                timeText = ts.Hours > 0
                    ? $"{ts.Hours}h {ts.Minutes}m remaining"
                    : $"{ts.Minutes}m remaining";
            }
            else
                timeText = "Estimating...";

            var mode = ReadActivePowerMode();
            return new BatteryDetailSnapshot(percent, isCharging, hasBattery, saver, timeText, mode);
        });
    }

    public static Task SetPowerModeAsync(PowerModeKind mode)
    {
        string guid = mode switch
        {
            PowerModeKind.PowerSaver => GuidPowerSaver,
            PowerModeKind.HighPerformance => GuidHighPerf,
            _ => GuidBalanced
        };

        return Task.Run(() =>
        {
            try
            {
                var psi = new ProcessStartInfo("powercfg", $"/setactive {guid}")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false
                };
                using var p = Process.Start(psi);
                p?.WaitForExit(2000);
            }
            catch
            {
                // Ignore if scheme not present
            }
        });
    }

    private static PowerModeKind ReadActivePowerMode()
    {
        try
        {
            var psi = new ProcessStartInfo("powercfg", "/getactivescheme")
            {
                RedirectStandardOutput = true,
                CreateNoWindow = true,
                UseShellExecute = false
            };
            using var p = Process.Start(psi);
            if (p == null) return PowerModeKind.Balanced;
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(1500);

            if (output.Contains(GuidPowerSaver, StringComparison.OrdinalIgnoreCase))
                return PowerModeKind.PowerSaver;
            if (output.Contains(GuidHighPerf, StringComparison.OrdinalIgnoreCase))
                return PowerModeKind.HighPerformance;
        }
        catch
        {
            // Ignore
        }
        return PowerModeKind.Balanced;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus lpSystemPowerStatus);
}
