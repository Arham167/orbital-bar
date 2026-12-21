using System;
using System.Windows;
using Taskbar.Native;

namespace Taskbar;

public partial class App : Application
{
    public static NativeTaskbarManager TaskbarManager { get; } = new();
    public static AppBarManager AppBarManager { get; } = new();
    public static KeyboardHook KeyboardHook { get; } = new();
    private static WheelWindow? _wheelWindow;
    private static LauncherWindow? _launcherWindow;
    private static OsdFlyoutWindow? _osdWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        AppDomain.CurrentDomain.ProcessExit += (_, _) => CleanupShell();
        DispatcherUnhandledException += (_, _) => CleanupShell();

        SetStartup(Services.ConfigService.Current.StartWithWindows);
        TaskbarManager.HideAndWatch();

        _wheelWindow = new WheelWindow();
        _launcherWindow = new LauncherWindow();
        _osdWindow = new OsdFlyoutWindow();

        KeyboardHook.OnHoldStart += () => _wheelWindow.OpenWheel();
        KeyboardHook.OnHoldEnd += () => _wheelWindow.CloseAndActivate();
        KeyboardHook.OnWinTap += () => _launcherWindow.OpenLauncher();
        KeyboardHook.OnAltSpace += () => _launcherWindow.OpenLauncher();
        KeyboardHook.OnMediaOrVolumeKey += () => _osdWindow.ShowOsd();
        KeyboardHook.Start();

        if (!Services.ConfigService.Current.HasCompletedOnboarding)
        {
            ShowOnboarding();
        }
    }

    public static void ShowSettings()
    {
        var win = new SettingsWindow();
        win.Show();
        win.Activate();
    }

    public static void ShowOnboarding()
    {
        var win = new OnboardingWindow();
        win.Show();
        win.Activate();
    }

    public static void SetStartup(bool enabled)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key == null) return;

            if (enabled)
            {
                var exePath = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exePath))
                    key.SetValue("OrbitalBar", $"\"{exePath}\"");
            }
            else
            {
                key.DeleteValue("OrbitalBar", throwOnMissingValue: false);
            }
        }
        catch
        {
            // Ignore registry permission errors
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        CleanupShell();
        base.OnExit(e);
    }

    public static void CleanupShell()
    {
        KeyboardHook.Dispose();
        AppBarManager.Dispose();
        TaskbarManager.Dispose();
    }
}
