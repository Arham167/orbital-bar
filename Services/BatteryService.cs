using System.Runtime.InteropServices;

namespace Taskbar.Services;

public readonly record struct BatterySnapshot(int Percent, bool IsCharging, bool HasBattery);

public static class BatteryService
{
    public static BatterySnapshot Read()
    {
        if (!GetSystemPowerStatus(out var s))
            return new BatterySnapshot(100, false, false);

        bool hasBattery = (s.BatteryFlag & 128) == 0; // 128 = No system battery
        int percent = s.BatteryLifePercent <= 100 ? s.BatteryLifePercent : 100;
        bool isCharging = s.ACLineStatus == 1;
        return new BatterySnapshot(percent, isCharging, hasBattery);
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

