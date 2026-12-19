using System;
using System.Runtime.InteropServices;

namespace Taskbar.Services;

public readonly record struct VolumeSnapshot(int Percent, bool IsMuted);

/// <summary>
/// Reads and toggles master volume/mute using Windows Core Audio COM (IAudioEndpointVolume).
/// </summary>
public static class VolumeService
{
    private static readonly Guid ClsidMMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidIAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");

    public static VolumeSnapshot Read()
    {
        var ep = GetEndpointVolume();
        if (ep == null) return new VolumeSnapshot(0, false);

        try
        {
            ep.GetMasterVolumeLevelScalar(out float level);
            ep.GetMute(out bool muted);
            return new VolumeSnapshot((int)Math.Round(level * 100), muted);
        }
        finally
        {
            Marshal.ReleaseComObject(ep);
        }
    }

    public static void ToggleMute()
    {
        var ep = GetEndpointVolume();
        if (ep == null) return;

        try
        {
            ep.GetMute(out bool muted);
            var guid = Guid.Empty;
            ep.SetMute(!muted, ref guid);
        }
        finally
        {
            Marshal.ReleaseComObject(ep);
        }
    }

    public static void SetVolume(float scalar)
    {
        var ep = GetEndpointVolume();
        if (ep == null) return;

        try
        {
            var guid = Guid.Empty;
            ep.SetMasterVolumeLevelScalar(Math.Clamp(scalar, 0f, 1f), ref guid);
        }
        finally
        {
            Marshal.ReleaseComObject(ep);
        }
    }

    public static void AdjustVolume(float delta)
    {
        var ep = GetEndpointVolume();
        if (ep == null) return;

        try
        {
            ep.GetMasterVolumeLevelScalar(out float level);
            float next = Math.Clamp(level + delta, 0f, 1f);
            var guid = Guid.Empty;
            ep.SetMasterVolumeLevelScalar(next, ref guid);
        }
        finally
        {
            Marshal.ReleaseComObject(ep);
        }
    }

    private static IAudioEndpointVolume? GetEndpointVolume()
    {
        try
        {
            var type = Type.GetTypeFromCLSID(ClsidMMDeviceEnumerator);
            if (type == null) return null;

            var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(type)!;
            try
            {
                enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out var device);
                try
                {
                    var iid = IidIAudioEndpointVolume;
                    device.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out var obj);
                    return (IAudioEndpointVolume)obj;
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
            return null;
        }
    }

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

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        int RegisterControlChangeNotify(IntPtr pNotify);
        int UnregisterControlChangeNotify(IntPtr pNotify);
        int GetChannelCount(out uint pnChannelCount);
        int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
        int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
        int GetMasterVolumeLevel(out float pfLevelDB);
        int GetMasterVolumeLevelScalar(out float pfLevel);
        int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
        int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
        int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
        int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }
}

