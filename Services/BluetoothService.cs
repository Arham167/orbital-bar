using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Taskbar.Services;

public readonly record struct BluetoothSnapshot(bool IsOn, string Label);

/// <summary>
/// Pure Win32 Bluetooth status &amp; connected-device reader (BluetoothAPIs.dll, zero NuGet dependencies).
/// </summary>
public static class BluetoothService
{
    public static Task<BluetoothSnapshot> GetStatusAsync()
    {
        return Task.Run(() =>
        {
            try
            {
                var radioParams = new BluetoothFindRadioParams { dwSize = (uint)Marshal.SizeOf<BluetoothFindRadioParams>() };
                IntPtr hFindRadio = BluetoothFindFirstRadio(ref radioParams, out IntPtr hRadio);
                if (hFindRadio == IntPtr.Zero)
                    return new BluetoothSnapshot(false, "BT Off");

                BluetoothFindRadioClose(hFindRadio);
                CloseHandle(hRadio);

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
                    var name = devInfo.szName?.Trim() ?? "";
                    if (!string.IsNullOrEmpty(name))
                    {
                        if (name.Length > 14) name = name[..13] + "…";
                        return new BluetoothSnapshot(true, name);
                    }
                }

                return new BluetoothSnapshot(true, "BT On");
            }
            catch
            {
                return new BluetoothSnapshot(false, "BT");
            }
        });
    }

    public static Task ToggleAsync()
    {
        return Task.Run(() =>
        {
            try
            {
                var script = @"
Add-Type -AssemblyName System.Runtime.WindowsRuntime
$asTaskGeneric = ([System.WindowsRuntimeSystemExtensions].GetMethods() | ? { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]
Function Await($WinRtTask, $ResultType) {
    $asTask = $asTaskGeneric.MakeGenericMethod($ResultType)
    $netTask = $asTask.Invoke($null, @($WinRtTask))
    $netTask.Wait(-1) | Out-Null
    $netTask.Result
}
[Windows.Devices.Radios.Radio,Windows.System.Devices,ContentType=WindowsRuntime] | Out-Null
$radios = Await ([Windows.Devices.Radios.Radio]::GetRadiosAsync()) ([System.Collections.Generic.IReadOnlyList[Windows.Devices.Radios.Radio]])
$bt = $radios | ? { $_.Kind -eq 'Bluetooth' } | select -First 1
if ($bt) {
    $next = if ($bt.State -eq 'On') { 'Off' } else { 'On' }
    Await ($bt.SetStateAsync($next)) ([Windows.Devices.Radios.RadioAccessStatus]) | Out-Null
}";
                var psi = new System.Diagnostics.ProcessStartInfo("powershell", $"-NoProfile -WindowStyle Hidden -Command \"{script.Replace("\"", "\\\"")}\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false
                };
                using var p = System.Diagnostics.Process.Start(psi);
                p?.WaitForExit(3000);
            }
            catch
            {
                // Ignore
            }
        });
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BluetoothFindRadioParams { public uint dwSize; }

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

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemTime
    {
        public ushort wYear, wMonth, wDayOfWeek, wDay, wHour, wMinute, wSecond, wMilliseconds;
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

    [DllImport("BluetoothAPIs.dll", SetLastError = true)]
    private static extern IntPtr BluetoothFindFirstRadio(ref BluetoothFindRadioParams pbtfrp, out IntPtr phRadio);

    [DllImport("BluetoothAPIs.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BluetoothFindRadioClose(IntPtr hFind);

    [DllImport("BluetoothAPIs.dll", SetLastError = true)]
    private static extern IntPtr BluetoothFindFirstDevice(ref BluetoothDeviceSearchParams pbtsp, ref BluetoothDeviceInfo pbtdi);

    [DllImport("BluetoothAPIs.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BluetoothFindDeviceClose(IntPtr hFind);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
}
