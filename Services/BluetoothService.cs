using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Windows.Devices.Radios;

namespace Taskbar.Services;

public readonly record struct BluetoothSnapshot(bool IsOn, string Label);

public readonly record struct BluetoothDeviceEntry(
    string Name,
    ulong Address,
    bool IsConnected);

/// <summary>
/// WinRT Radio + Win32 BluetoothAPIs.dll status, paired-device list, and fast async toggle.
/// </summary>
public static class BluetoothService
{
    public static async Task<BluetoothSnapshot> GetStatusAsync()
    {
        try
        {
            var radios = await Radio.GetRadiosAsync();
            var btRadio = radios.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
            if (btRadio == null || btRadio.State != RadioState.On)
                return new BluetoothSnapshot(false, "BT Off");

            var connectedName = await Task.Run(GetFirstConnectedDeviceName);
            if (!string.IsNullOrEmpty(connectedName))
            {
                if (connectedName.Length > 14) connectedName = connectedName[..13] + "…";
                return new BluetoothSnapshot(true, connectedName);
            }

            return new BluetoothSnapshot(true, "BT On");
        }
        catch
        {
            return new BluetoothSnapshot(false, "BT");
        }
    }

    public static async Task<bool> ToggleAsync()
    {
        try
        {
            var radios = await Radio.GetRadiosAsync();
            var btRadio = radios.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
            if (btRadio == null) return false;

            var next = btRadio.State == RadioState.On ? RadioState.Off : RadioState.On;
            await btRadio.SetStateAsync(next);
            return next == RadioState.On;
        }
        catch
        {
            return false;
        }
    }

    public static Task<List<BluetoothDeviceEntry>> GetPairedDevicesAsync()
    {
        return Task.Run(() =>
        {
            var list = new List<BluetoothDeviceEntry>();
            try
            {
                var devParams = new BluetoothDeviceSearchParams
                {
                    dwSize = (uint)Marshal.SizeOf<BluetoothDeviceSearchParams>(),
                    fReturnConnected = true,
                    fReturnRemembered = true,
                    fReturnAuthenticated = true,
                    fReturnUnknown = false,
                    fIssueInquiry = false,
                    cTimeoutMultiplier = 0
                };

                var devInfo = new BluetoothDeviceInfo { dwSize = (uint)Marshal.SizeOf<BluetoothDeviceInfo>() };
                IntPtr hFind = BluetoothFindFirstDevice(ref devParams, ref devInfo);
                if (hFind == IntPtr.Zero) return list;

                try
                {
                    do
                    {
                        var name = devInfo.szName?.Trim() ?? "";
                        if (!string.IsNullOrEmpty(name))
                            list.Add(new BluetoothDeviceEntry(name, devInfo.Address, devInfo.fConnected));
                    } while (BluetoothFindNextDevice(hFind, ref devInfo));
                }
                finally
                {
                    BluetoothFindDeviceClose(hFind);
                }
            }
            catch
            {
                // Ignore
            }

            return list
                .OrderByDescending(d => d.IsConnected)
                .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        });
    }

    private static string? GetFirstConnectedDeviceName()
    {
        try
        {
            var devParams = new BluetoothDeviceSearchParams
            {
                dwSize = (uint)Marshal.SizeOf<BluetoothDeviceSearchParams>(),
                fReturnConnected = true,
                fReturnRemembered = false,
                fReturnAuthenticated = false,
                fReturnUnknown = false,
                fIssueInquiry = false,
                cTimeoutMultiplier = 0
            };

            var devInfo = new BluetoothDeviceInfo { dwSize = (uint)Marshal.SizeOf<BluetoothDeviceInfo>() };
            IntPtr hFindDev = BluetoothFindFirstDevice(ref devParams, ref devInfo);
            if (hFindDev != IntPtr.Zero)
            {
                BluetoothFindDeviceClose(hFindDev);
                return devInfo.szName?.Trim();
            }
        }
        catch
        {
            // Ignore
        }
        return null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BluetoothDeviceSearchParams
    {
        public uint dwSize;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnAuthenticated;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnRemembered;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnUnknown;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnConnected;
        [MarshalAs(UnmanagedType.Bool)] public bool fIssueInquiry;
        public byte cTimeoutMultiplier;
        public IntPtr hRadio;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct BluetoothDeviceInfo
    {
        public uint dwSize;
        public ulong Address;
        public uint ulClassofDevice;
        [MarshalAs(UnmanagedType.Bool)] public bool fConnected;
        [MarshalAs(UnmanagedType.Bool)] public bool fRemembered;
        [MarshalAs(UnmanagedType.Bool)] public bool fAuthenticated;
        public SystemTime stLastSeen;
        public SystemTime stLastUsed;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)]
        public string szName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemTime
    {
        public ushort wYear, wMonth, wDayOfWeek, wDay, wHour, wMinute, wSecond, wMilliseconds;
    }

    [DllImport("BluetoothAPIs.dll", SetLastError = true)]
    private static extern IntPtr BluetoothFindFirstDevice(ref BluetoothDeviceSearchParams pbtsp, ref BluetoothDeviceInfo pbtdi);

    [DllImport("BluetoothAPIs.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BluetoothFindNextDevice(IntPtr hFind, ref BluetoothDeviceInfo pbtdi);

    [DllImport("BluetoothAPIs.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BluetoothFindDeviceClose(IntPtr hFind);
}
