using System;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Windows.Media;

namespace Taskbar.Services;

public readonly record struct MediaSnapshot(
    bool IsPlaying,
    string Title,
    string ExePath = "",
    string Artist = "",
    ImageSource? Thumbnail = null);

/// <summary>
/// Detects processes actively outputting audio via WASAPI (IAudioSessionManager2 + IAudioMeterInformation),
/// including custom music players that don't register with Windows SMTC, and sends VK_MEDIA_PLAY_PAUSE.
/// </summary>
public static class MediaService
{
    private const byte VkMediaNextTrack = 0xB0;
    private const byte VkMediaPrevTrack = 0xB1;
    private const byte VkMediaPlayPause = 0xB3;
    private const uint KeyeventfKeyup = 0x0002;
    private static readonly Guid ClsidMMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidIAudioSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
    private static readonly Guid IidIAudioMeterInformation = new("C02216F6-8C67-4B5B-9D00-D008E73E0064");

    public static void TogglePlayPause() => SendMediaKey(VkMediaPlayPause);
    public static void NextTrack() => SendMediaKey(VkMediaNextTrack);
    public static void PrevTrack() => SendMediaKey(VkMediaPrevTrack);

    private static void SendMediaKey(byte vk)
    {
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, KeyeventfKeyup, UIntPtr.Zero);
    }

    public static MediaSnapshot ReadActiveMedia()
    {
        return ReadWasapiMedia();
    }

    /// <summary>
    /// Returns the current master audio output peak level in [0.0, 1.0] via IAudioMeterInformation.
    /// </summary>
    public static float GetAudioPeakLevel()
    {
        try
        {
            var type = Type.GetTypeFromCLSID(ClsidMMDeviceEnumerator);
            if (type == null) return 0f;
            var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(type)!;
            try
            {
                enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out var device);
                try
                {
                    var iid = IidIAudioMeterInformation;
                    device.Activate(ref iid, 23, IntPtr.Zero, out var meterObj);
                    if (meterObj is IAudioMeterInformation meter)
                    {
                        try
                        {
                            meter.GetPeakValue(out float peak);
                            return Math.Clamp(peak, 0f, 1f);
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(meter);
                        }
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(device);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(enumerator);
            }
        }
        catch { }
        return 0f;
    }

    /// <summary>
    /// Attempts to read title, artist, and album art from Windows SMTC.
    /// </summary>
    public static async System.Threading.Tasks.Task<MediaSnapshot?> TryGetSmtcInfoAsync()
    {
        try
        {
            var mgr = await Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = mgr?.GetCurrentSession();
            if (session == null) return null;

            var props = await session.TryGetMediaPropertiesAsync();
            if (props == null || string.IsNullOrWhiteSpace(props.Title)) return null;

            var playback = session.GetPlaybackInfo();
            bool isPlaying = playback?.PlaybackStatus == Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

            ImageSource? art = null;
            if (props.Thumbnail != null)
            {
                try
                {
                    using var stream = await props.Thumbnail.OpenReadAsync();
                    using var netStream = System.IO.WindowsRuntimeStreamExtensions.AsStreamForRead(stream);
                    var bmp = new System.Windows.Media.Imaging.BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = 96;
                    bmp.StreamSource = netStream;
                    bmp.EndInit();
                    bmp.Freeze();
                    art = bmp;
                }
                catch { }
            }

            return new MediaSnapshot(isPlaying, props.Title, "", props.Artist ?? "", art);
        }
        catch
        {
            return null;
        }
    }

    private static MediaSnapshot ReadWasapiMedia()
    {
        try
        {
            var type = Type.GetTypeFromCLSID(ClsidMMDeviceEnumerator);
            if (type == null) return new MediaSnapshot(false, "Media");

            var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(type)!;
            try
            {
                enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out var device);
                try
                {
                    var iid = IidIAudioSessionManager2;
                    device.Activate(ref iid, 23, IntPtr.Zero, out var mgrObj);
                    var mgr = (IAudioSessionManager2)mgrObj;
                    try
                    {
                        mgr.GetSessionEnumerator(out var sessionEnum);
                        try
                        {
                            sessionEnum.GetCount(out int count);
                            for (int i = 0; i < count; i++)
                            {
                                sessionEnum.GetSession(i, out var ctrl);
                                try
                                {
                                    if (ctrl is IAudioSessionControl2 ctrl2)
                                    {
                                        ctrl2.GetProcessId(out uint pid);
                                        if (pid == 0) continue;

                                        bool isActive = false;
                                        if (ctrl.GetState(out int state) == 0 && state == 1 /* AudioSessionStateActive */)
                                            isActive = true;
                                        else if (ctrl is IAudioMeterInformation meter)
                                        {
                                            meter.GetPeakValue(out float peak);
                                            if (peak > 0.0001f) isActive = true;
                                        }

                                        if (isActive)
                                        {
                                            using var proc = Process.GetProcessById((int)pid);
                                            var title = proc.MainWindowTitle;
                                            if (string.IsNullOrWhiteSpace(title))
                                            {
                                                // Browsers (Brave/Chrome) run audio in a windowless subprocess; grab the main window's title
                                                var siblings = Process.GetProcessesByName(proc.ProcessName);
                                                try
                                                {
                                                    foreach (var sibling in siblings)
                                                    {
                                                        if (!string.IsNullOrWhiteSpace(sibling.MainWindowTitle))
                                                        {
                                                            title = sibling.MainWindowTitle;
                                                            break;
                                                        }
                                                    }
                                                }
                                                finally
                                                {
                                                    foreach (var sibling in siblings) sibling.Dispose();
                                                }
                                            }
                                            if (string.IsNullOrWhiteSpace(title)) title = proc.ProcessName;
                                            if (title.Length > 45) title = title[..44] + "…";
                                            string exe = "";
                                            try { exe = proc.MainModule?.FileName ?? ""; } catch { }
                                            return new MediaSnapshot(true, title, exe);
                                        }
                                    }
                                }
                                catch
                                {
                                    // Ignore individual session errors
                                }
                                finally
                                {
                                    Marshal.ReleaseComObject(ctrl);
                                }
                            }
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(sessionEnum);
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(mgr);
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(device);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(enumerator);
            }
        }
        catch
        {
            // Ignore
        }

        return new MediaSnapshot(false, "Media");
    }

    public static string GetWifiStatusText()
    {
        if (!IsWifiConnected()) return "No Net";
        try
        {
            var psi = new ProcessStartInfo("netsh", "wlan show interfaces")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p != null)
            {
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit(300);
                foreach (var line in output.Split('\n'))
                {
                    var trimmed = line.Trim();
                    if (trimmed.StartsWith("SSID", StringComparison.OrdinalIgnoreCase) && !trimmed.StartsWith("BSSID", StringComparison.OrdinalIgnoreCase))
                    {
                        int colon = trimmed.IndexOf(':');
                        if (colon > 0)
                        {
                            var ssid = trimmed[(colon + 1)..].Trim();
                            if (!string.IsNullOrEmpty(ssid))
                                return ssid.Length > 12 ? ssid[..11] + "…" : ssid;
                        }
                    }
                }
            }
        }
        catch
        {
            // Fallback
        }
        return "Wi-Fi";
    }

    public static bool IsWifiConnected()
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 &&
                    ni.OperationalStatus == OperationalStatus.Up)
                {
                    return true;
                }
            }
        }
        catch
        {
            // Ignore
        }
        return false;
    }

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int NotImpl1();
        [PreserveSig]
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppDevice);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        int NotImpl1();
        int NotImpl2();
        [PreserveSig]
        int GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig]
        int GetCount(out int sessionCount);
        [PreserveSig]
        int GetSession(int sessionIndex, out IAudioSessionControl session);
    }

    [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl
    {
        [PreserveSig]
        int GetState(out int pRetVal);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        int NotImpl1();
        int NotImpl2();
        int NotImpl3();
        int NotImpl4();
        int NotImpl5();
        int NotImpl6();
        int NotImpl7();
        int NotImpl8();
        int NotImpl9();
        int NotImpl10();
        int NotImpl11();
        [PreserveSig]
        int GetProcessId(out uint retVal);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeterInformation
    {
        [PreserveSig]
        int GetPeakValue(out float pfPeak);
    }
}
