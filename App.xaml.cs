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
