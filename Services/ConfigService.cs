using System;
using System.IO;
using System.Text.Json;

namespace Taskbar.Services;

public sealed class OrbitalConfig
{
    /// <summary>Virtual-key code for the App Wheel trigger (default 0xC0 = '`' / '~').</summary>
    public int WheelTriggerVk { get; set; } = 0xC0;

    /// <summary>Human-readable label for the trigger key.</summary>
    public string WheelTriggerLabel { get; set; } = "` / ~";

    /// <summary>Hold delay in milliseconds before the wheel opens.</summary>
    public int WheelHoldDelayMs { get; set; } = 180;

    /// <summary>Hover delay in milliseconds before the bottom pill reveals.</summary>
    public int PillRevealDelayMs { get; set; } = 120;

    /// <summary>Delay in milliseconds before the bottom pill hides after leaving.</summary>
    public int PillHideDelayMs { get; set; } = 350;

    /// <summary>Auto-hide duration in milliseconds for OSD flyouts.</summary>
    public int FlyoutAutoHideMs { get; set; } = 2500;

    /// <summary>Whether OrbitalBar starts automatically with Windows.</summary>
    public bool StartWithWindows { get; set; } = true;

    /// <summary>Whether OrbitalBar should run elevated (for hotkeys/OSD over admin games &amp; Task Manager).</summary>
    public bool RunAsAdmin { get; set; } = false;

    /// <summary>Whether the user has completed or skipped the first-run onboarding.</summary>
    public bool HasCompletedOnboarding { get; set; } = false;

    /// <summary>Pinned world clock TimeZoneInfo IDs shown in the Calendar flyout.</summary>
    public System.Collections.Generic.List<string> PinnedTimeZones { get; set; } = new() { "UTC" };

    /// <summary>Whether to display 24-hour time (true) or 12-hour AM/PM time (false).</summary>
    public bool Use24HourTime { get; set; } = true;
}

public static class ConfigService
{
    private static readonly string ConfigDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OrbitalBar");
    private static readonly string ConfigPath = Path.Combine(ConfigDir, "config.json");
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private static OrbitalConfig? _current;

    public static OrbitalConfig Current => _current ??= Load();

    public static event Action<OrbitalConfig>? ConfigChanged;

    public static OrbitalConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var json = File.ReadAllText(ConfigPath);
                var cfg = JsonSerializer.Deserialize<OrbitalConfig>(json);
                if (cfg != null)
                {
                    _current = cfg;
                    return cfg;
                }
            }
        }
        catch
        {
            // Fall back to defaults
        }

        _current = new OrbitalConfig();
        Save(_current);
        return _current;
    }

    public static void Save(OrbitalConfig config)
    {
        _current = config;
        try
        {
            Directory.CreateDirectory(ConfigDir);
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(config, JsonOpts));
        }
        catch
        {
            // Ignore write errors
        }
        ConfigChanged?.Invoke(config);
    }
}

