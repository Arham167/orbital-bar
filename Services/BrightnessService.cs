using System;
using System.Management;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Taskbar.Services;

public readonly record struct BrightnessSnapshot(bool IsSupported, int Percent, bool NightLightOn);

public static class BrightnessService
{
    private const string NightLightRegPath =
        @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";

    private static ManagementEventWatcher? _brightnessWatcher;

    public static void StartBrightnessWatcher(Action<int> onBrightnessChanged)
    {
        try
        {
            _brightnessWatcher?.Stop();
            _brightnessWatcher?.Dispose();
            _brightnessWatcher = new ManagementEventWatcher(
                new ManagementScope(@"root\WMI"),
                new EventQuery("SELECT * FROM WmiMonitorBrightnessEvent"));
            _brightnessWatcher.EventArrived += (_, args) =>
            {
                try
                {
                    var val = args.NewEvent["Brightness"];
                    if (val != null)
                        onBrightnessChanged(Math.Clamp(Convert.ToInt32(val), 0, 100));
                }
                catch { }
            };
            _brightnessWatcher.Start();
        }
        catch
        {
            // Desktop / external monitors without WMI brightness events
        }
    }

    public static Task<BrightnessSnapshot> ReadAsync()
    {
        return Task.Run(() =>
        {
            var (supported, percent) = ReadWmiBrightness();
            bool nightLight = IsNightLightOn();
            return new BrightnessSnapshot(supported, percent, nightLight);
        });
    }

    public static Task SetBrightnessAsync(int percent)
    {
        int clamped = Math.Clamp(percent, 0, 100);
        return Task.Run(() =>
        {
            try
            {
                using var searcher = new ManagementObjectSearcher(
                    @"root\WMI",
                    "SELECT * FROM WmiMonitorBrightnessMethods");
                foreach (ManagementObject obj in searcher.Get())
                {
                    using (obj)
                    {
                        obj.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)clamped });
                    }
                }
            }
            catch
            {
                // External monitors or unsupported displays fail silently
            }
        });
    }

    private static (bool Supported, int Percent) ReadWmiBrightness()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\WMI",
                "SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active=True");
            foreach (ManagementObject obj in searcher.Get())
            {
                using (obj)
                {
                    var val = obj["CurrentBrightness"];
                    if (val != null)
                        return (true, Math.Clamp(Convert.ToInt32(val), 0, 100));
                }
            }
        }
        catch
        {
            // Not supported (e.g. desktop external monitor)
        }
        return (false, 100);
    }

    public static bool IsNightLightOn()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(NightLightRegPath);
            if (key?.GetValue("Data") is byte[] data && data.Length > 18)
                return data[18] == 0x15;
        }
        catch
        {
            // Ignore registry errors
        }
        return false;
    }

    public static Task<bool> ToggleNightLightAsync()
    {
        return Task.Run(() =>
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(NightLightRegPath, writable: true);
                if (key?.GetValue("Data") is not byte[] data || data.Length < 25)
                    return false;

                bool currentlyOn = data[18] == 0x15;
                byte[] updated;

                if (currentlyOn)
                {
                    updated = new byte[41];
                    Array.Copy(data, 0, updated, 0, Math.Min(data.Length, 41));
                    updated[18] = 0x13;
                    for (int i = 23; i < 41; i++)
                        updated[i] = 0x00;
                    if (updated.Length > 24)
                    {
                        updated[23] = 0x10;
                        updated[24] = 0x00;
                    }
                }
                else
                {
                    updated = new byte[43];
                    Array.Copy(data, 0, updated, 0, Math.Min(data.Length, 43));
                    updated[18] = 0x15;
                    updated[23] = 0x10;
                    updated[24] = 0x00;
                    // Copy tail bytes if present, otherwise standard enable marker
                    if (data.Length >= 41)
                    {
                        updated[41] = 0x00;
                        updated[42] = 0x00;
                    }
                }

                // Increment timestamp bytes [10..14] so Windows Shell picks up the change
                for (int i = 10; i < 15 && i < updated.Length; i++)
                {
                    if (updated[i] < 0xFF)
                    {
                        updated[i]++;
                        break;
                    }
                    updated[i] = 0x00;
                }

                key.SetValue("Data", updated, RegistryValueKind.Binary);
                return !currentlyOn;
            }
            catch
            {
                return IsNightLightOn();
            }
        });
    }
}

