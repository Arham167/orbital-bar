using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using Taskbar.Native;

namespace Taskbar;

public partial class App : Application
{
    public static NativeTaskbarManager TaskbarManager { get; } = new();
    public static AppBarManager AppBarManager { get; } = new();
    public static KeyboardHook KeyboardHook { get; } = new();

    private static Mutex? _instanceMutex;
    private static Process? _watchdogProcess;
    private static WheelWindow? _wheelWindow;
    private static LauncherWindow? _launcherWindow;
    private static OsdFlyoutWindow? _osdWindow;
    private static SettingsWindow? _settingsWindow;
    private static OnboardingWindow? _onboardingWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Length >= 2 && e.Args[0].Equals("--watchdog", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(e.Args[1], out int parentPid))
        {
            RunWatchdog(parentPid);
            Shutdown();
            return;
        }
        if (e.Args.Any(a => a.Equals("--enable-admin", StringComparison.OrdinalIgnoreCase)))
        {
            var cfg = Services.ConfigService.Current;
            cfg.RunAsAdmin = true;
            Services.ConfigService.Save(cfg);
        }

        if (Services.ConfigService.Current.RunAsAdmin && !IsRunningAsAdmin())
        {
            if (RelaunchAsAdmin(releaseMutex: false))
            {
                Shutdown();
                return;
            }
        }

        _instanceMutex = new Mutex(true, @"Local\OrbitalBar_SingleInstance_Mutex", out bool createdNew);
        if (!createdNew)
        {
            _instanceMutex.Dispose();
            _instanceMutex = null;
            Shutdown();
            return;
        }

        base.OnStartup(e);

        AppDomain.CurrentDomain.ProcessExit += (_, _) => CleanupShell();
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            LogCrash(args.ExceptionObject as Exception, "AppDomain.UnhandledException");
            CleanupShell();
        };
        DispatcherUnhandledException += (_, args) =>
        {
            LogCrash(args.Exception, "DispatcherUnhandledException");
            CleanupShell();
        };

        SetStartup(Services.ConfigService.Current.StartWithWindows);
        TaskbarManager.HideAndWatch();
        StartWatchdog();

        Services.BrightnessService.StartBrightnessWatcher(pct =>
            Dispatcher.BeginInvoke(() => GetOrCreateOsd().ShowBrightnessOsd(pct)));

        KeyboardHook.OnHoldStart += () => GetOrCreateWheel().OpenWheel();
        KeyboardHook.OnHoldEnd += () => _wheelWindow?.CloseAndActivate();
        KeyboardHook.OnWinTap += () => GetOrCreateLauncher().OpenLauncher();
        KeyboardHook.OnAltSpace += () => GetOrCreateLauncher().OpenLauncher();
        KeyboardHook.OnMediaOrVolumeKey += () => GetOrCreateOsd().ShowOsd();
        KeyboardHook.Start();

        if (!Services.ConfigService.Current.HasCompletedOnboarding)
        {
            ShowOnboarding();
        }
    }

    private static WheelWindow GetOrCreateWheel()
    {
        if (_wheelWindow == null)
        {
            _wheelWindow = new WheelWindow();
            _wheelWindow.Closed += (_, _) => _wheelWindow = null;
        }
        return _wheelWindow;
    }

    private static LauncherWindow GetOrCreateLauncher()
    {
        if (_launcherWindow == null)
        {
            _launcherWindow = new LauncherWindow();
            _launcherWindow.Closed += (_, _) => _launcherWindow = null;
        }
        return _launcherWindow;
    }

    private static OsdFlyoutWindow GetOrCreateOsd()
    {
        if (_osdWindow == null)
        {
            _osdWindow = new OsdFlyoutWindow();
            _osdWindow.Closed += (_, _) => _osdWindow = null;
        }
        return _osdWindow;
    }

    public static void ToggleSettings()
    {
        if (_settingsWindow is { IsLoaded: true })
        {
            _settingsWindow.Close();
            return;
        }

        ShowSettings();
    }

    public static void ShowSettings()
    {
        if (_settingsWindow is { IsLoaded: true })
        {
            if (_settingsWindow.WindowState == WindowState.Minimized)
                _settingsWindow.WindowState = WindowState.Normal;
            _settingsWindow.Activate();
            _settingsWindow.Focus();
            return;
        }

        _settingsWindow = new SettingsWindow();
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    public static void ShowOnboarding()
    {
        if (_onboardingWindow is { IsLoaded: true })
        {
            if (_onboardingWindow.WindowState == WindowState.Minimized)
                _onboardingWindow.WindowState = WindowState.Normal;
            _onboardingWindow.Activate();
            _onboardingWindow.Focus();
            return;
        }

        _onboardingWindow = new OnboardingWindow();
        _onboardingWindow.Closed += (_, _) => _onboardingWindow = null;
        _onboardingWindow.Show();
        _onboardingWindow.Activate();
    }

    public static bool IsRunningAsAdmin()
    {
        try
        {
            using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            var principal = new System.Security.Principal.WindowsPrincipal(id);
            return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    public static bool RelaunchAsAdmin(bool releaseMutex = true)
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exePath)) return false;

            if (releaseMutex && _instanceMutex != null)
            {
                try { _instanceMutex.ReleaseMutex(); } catch { }
                _instanceMutex.Dispose();
                _instanceMutex = null;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                UseShellExecute = true,
                Verb = "runas"
            });

            if (releaseMutex)
                Application.Current.Shutdown();

            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void SetStartup(bool enabled)
    {
        // Clean up legacy HKCU Run entry if present
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", writable: true);
            key?.DeleteValue("OrbitalBar", throwOnMissingValue: false);
        }
        catch { }

        // Manage elevated Task Scheduler entry when RunAsAdmin is enabled
        bool runAsAdmin = Services.ConfigService.Current.RunAsAdmin;
        try
        {
            var exePath = Environment.ProcessPath;
            if (enabled && runAsAdmin && !string.IsNullOrEmpty(exePath))
            {
                var escapedExe = System.Security.SecurityElement.Escape(exePath);
                var xml = $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id=""Author"">
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>false</AllowHardTerminate>
    <StartWhenAvailable>true</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Enabled>true</Enabled>
  </Settings>
  <Actions Context=""Author"">
    <Exec>
      <Command>{escapedExe}</Command>
    </Exec>
  </Actions>
</Task>";
                var tempXml = Path.Combine(Path.GetTempPath(), "OrbitalBarTask.xml");
                File.WriteAllText(tempXml, xml, System.Text.Encoding.Unicode);
                try
                {
                    using var p = Process.Start(new ProcessStartInfo("schtasks",
                        $"/Create /TN \"OrbitalBar\" /XML \"{tempXml}\" /F")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false
                    });
                    p?.WaitForExit(3000);
                }
                finally
                {
                    try { File.Delete(tempXml); } catch { }
                }
            }
            else
            {
                using var p = Process.Start(new ProcessStartInfo("schtasks", "/Delete /TN \"OrbitalBar\" /F")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false
                });
                p?.WaitForExit(2000);
            }
        }
        catch { }

        // Use Startup folder shortcut only for non-admin mode (avoids UAC prompt on logon when RunAsAdmin is enabled)
        try
        {
            var startupDir = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            var lnkPath = Path.Combine(startupDir, "OrbitalBar.lnk");

            if (enabled && !runAsAdmin)
            {
                var exePath = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exePath))
                {
                    var shellType = Type.GetTypeFromProgID("WScript.Shell");
                    dynamic? shell = shellType != null ? Activator.CreateInstance(shellType) : null;
                    if (shell != null)
                    {
                        dynamic? shortcut = null;
                        try
                        {
                            shortcut = shell.CreateShortcut(lnkPath);
                            shortcut.TargetPath = exePath;
                            shortcut.WorkingDirectory = Path.GetDirectoryName(exePath) ?? "";
                            shortcut.Save();
                        }
                        finally
                        {
                            if (shortcut != null && System.Runtime.InteropServices.Marshal.IsComObject(shortcut))
                                System.Runtime.InteropServices.Marshal.ReleaseComObject(shortcut);
                            if (System.Runtime.InteropServices.Marshal.IsComObject(shell))
                                System.Runtime.InteropServices.Marshal.ReleaseComObject(shell);
                        }
                    }
                }
            }
            else if (File.Exists(lnkPath))
            {
                File.Delete(lnkPath);
            }
        }
        catch
        {
            // Ignore startup folder errors
        }
    }

    private static void LogCrash(Exception? ex, string source)
    {
        try
        {
            var logDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "OrbitalBar", "logs");
            Directory.CreateDirectory(logDir);
            var logFile = Path.Combine(logDir, $"crash_{DateTime.Now:yyyyMMdd_HHmmss}.log");
            var content = $"[{DateTime.Now:O}] {source}\n{ex}\n";
            File.WriteAllText(logFile, content);
        }
        catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        CleanupShell();
        _instanceMutex?.ReleaseMutex();
        _instanceMutex?.Dispose();
        _instanceMutex = null;
        base.OnExit(e);
    }

    public static void CleanupShell()
    {
        StopWatchdog();
        KeyboardHook.Dispose();
        AppBarManager.Dispose();
        TaskbarManager.Dispose();
    }

    private static void StartWatchdog()
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exePath)) return;

            _watchdogProcess = Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = $"--watchdog {Environment.ProcessId}",
                UseShellExecute = false,
                CreateNoWindow = true
            });
        }
        catch { }
    }

    private static void StopWatchdog()
    {
        try
        {
            if (_watchdogProcess is { HasExited: false })
            {
                _watchdogProcess.Kill();
            }
            _watchdogProcess?.Dispose();
            _watchdogProcess = null;
        }
        catch { }
    }

    private static void RunWatchdog(int parentPid)
    {
        try
        {
            using var parent = Process.GetProcessById(parentPid);
            parent.WaitForExit();
            Thread.Sleep(1500);
        }
        catch
        {
            // Parent already exited
        }

        NativeTaskbarManager.RestoreAll();
    }
}
