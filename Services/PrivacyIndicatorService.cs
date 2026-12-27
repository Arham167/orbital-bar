using System;
using System.Collections.Generic;
using Microsoft.Win32;

namespace Taskbar.Services;

public readonly record struct PrivacyStatus(
    IReadOnlyList<string> CameraApps,
    IReadOnlyList<string> MicrophoneApps,
    IReadOnlyList<string> LocationApps)
{
    public bool AnyActive => CameraApps.Count > 0 || MicrophoneApps.Count > 0 || LocationApps.Count > 0;
}

/// <summary>
/// Polls Windows CapabilityAccessManager ConsentStore in HKCU to detect
/// which apps are actively using the camera, microphone, or location.
/// </summary>
public static class PrivacyIndicatorService
{
    private const string ConsentStoreBase = @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore";

    public static PrivacyStatus ReadActive() =>
        new(
            ReadActiveApps("webcam"),
            ReadActiveApps("microphone"),
            ReadActiveApps("location"));

    private static List<string> ReadActiveApps(string capability)
    {
        var active = new List<string>();
        try
        {
            using var capKey = Registry.CurrentUser.OpenSubKey($@"{ConsentStoreBase}\{capability}");
            if (capKey == null) return active;

            CheckSubKeys(capKey, active);

            using var nonPackaged = capKey.OpenSubKey("NonPackaged");
            if (nonPackaged != null)
            {
                CheckSubKeys(nonPackaged, active);
            }
        }
        catch
        {
            // Ignore registry access errors
        }
        return active;
    }

    private static void CheckSubKeys(RegistryKey parent, List<string> active)
    {
        foreach (var name in parent.GetSubKeyNames())
        {
            if (name.Equals("NonPackaged", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                using var sub = parent.OpenSubKey(name);
                if (sub == null) continue;

                var startObj = sub.GetValue("LastUsedTimeStart");
                var stopObj = sub.GetValue("LastUsedTimeStop");
                if (startObj is long start && start > 0 && stopObj is long stop && stop == 0)
                {
                    active.Add(FormatAppName(name));
                }
            }
            catch { }
        }
    }

    private static string FormatAppName(string keyName)
    {
        // NonPackaged keys use '#' as path separators
        var normalized = keyName.Replace('#', '\\');
        var fileName = System.IO.Path.GetFileNameWithoutExtension(normalized);
        if (!string.IsNullOrWhiteSpace(fileName))
            return fileName;

        // UWP package family name: take the prefix before '_'
        int idx = keyName.IndexOf('_');
        return idx > 0 ? keyName[..idx] : keyName;
    }
}

