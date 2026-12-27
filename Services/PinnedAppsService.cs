using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Taskbar.Services;

public sealed class PinnedApp
{
    public string Label { get; set; } = "";
    public string ExePath { get; set; } = "";
    public string Args { get; set; } = "";
    public string WorkingDir { get; set; } = "";
    public string Aumid { get; set; } = "";
    public string Group { get; set; } = "";
}

public static class PinnedAppsService
{
    private static readonly string ConfigDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OrbitalBar");
    private static readonly string ConfigPath = Path.Combine(ConfigDir, "pinned.json");
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, ImageSource?> IconCache = new(StringComparer.OrdinalIgnoreCase);
    private static List<PinnedApp>? _cachedPins;

    public static List<PinnedApp> Load()
    {
        if (_cachedPins != null) return _cachedPins;

        try
        {
            if (File.Exists(ConfigPath))
            {
                var json = File.ReadAllText(ConfigPath);
                var list = JsonSerializer.Deserialize<List<PinnedApp>>(json);
                if (list is { Count: > 0 })
                {
                    _cachedPins = list;
                    return list;
                }
            }
        }
        catch
        {
            // Fall back to defaults
        }

        var defaults = AutoDetectInitialPins();
        Save(defaults);
        return defaults;
    }

    private static List<PinnedApp> AutoDetectInitialPins()
    {
        var result = new List<PinnedApp>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Scan Windows Taskbar pins (.lnk shortcuts)
        try
        {
            string taskBarPinsDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
            if (Directory.Exists(taskBarPinsDir))
            {
                var shellType = Type.GetTypeFromProgID("WScript.Shell");
                dynamic? shell = shellType != null ? Activator.CreateInstance(shellType) : null;
                if (shell != null)
                {
                    try
                    {
                        foreach (var lnk in Directory.EnumerateFiles(taskBarPinsDir, "*.lnk"))
                        {
                            if (result.Count >= 10) break;
                            dynamic? shortcut = null;
                            try
                            {
                                shortcut = shell.CreateShortcut(lnk);
                                string target = shortcut.TargetPath as string ?? "";
                                string args = shortcut.Arguments as string ?? "";
                                if (string.IsNullOrWhiteSpace(target) || !File.Exists(target)) continue;

                                string key = $"{target}|{args}";
                                if (!seen.Add(key)) continue;

                                result.Add(new PinnedApp
                                {
                                    Label = Path.GetFileNameWithoutExtension(lnk),
                                    ExePath = target,
                                    Args = args,
                                    WorkingDir = shortcut.WorkingDirectory as string ?? ""
                                });
                            }
                            catch { }
                            finally
                            {
                                if (shortcut != null && Marshal.IsComObject(shortcut))
                                    Marshal.ReleaseComObject(shortcut);
                            }
                        }
                    }
                    finally
                    {
                        if (Marshal.IsComObject(shell))
                            Marshal.ReleaseComObject(shell);
                    }
                }
            }
        }
        catch { }

        // 2. Fill remaining slots (up to 8) from currently open apps
        try
        {
            var procs = Process.GetProcesses();
            try
            {
                foreach (var proc in procs)
                {
                    if (result.Count >= 8) break;
                    try
                    {
                        if (proc.MainWindowHandle == IntPtr.Zero) continue;
                        if (string.IsNullOrWhiteSpace(proc.MainWindowTitle)) continue;
                        string? exe = proc.MainModule?.FileName;
                        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe)) continue;
                        if (proc.ProcessName.Equals("OrbitalBar", StringComparison.OrdinalIgnoreCase) ||
                            proc.ProcessName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
                            continue;

                        string key = $"{exe}|";
                        if (!seen.Add(key)) continue;

                        result.Add(new PinnedApp
                        {
                            Label = proc.ProcessName,
                            ExePath = exe
                        });
                    }
                    catch { }
                }
            }
            finally
            {
                foreach (var proc in procs) proc.Dispose();
            }
        }
        catch { }

        return result;
    }

    public static void Save(List<PinnedApp> apps)
    {
        _cachedPins = apps;
        try
        {
            Directory.CreateDirectory(ConfigDir);
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(apps, JsonOpts));
        }
        catch
        {
            // Ignore write errors
        }
    }

    public static ImageSource? GetIcon(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return null;
        if (IconCache.TryGetValue(exePath, out var cached) && cached != null)
            return cached;

        var extracted = ExtractIconUncached(exePath);
        if (extracted != null)
            IconCache[exePath] = extracted;
        return extracted;
    }

    private static ImageSource? ExtractIconUncached(string exePath)
    {

        // UWP / Microsoft Store apps store their logos as PNGs in Assets\ rather than inside the .exe
        if (exePath.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase))
        {
            var uwpIcon = TryGetUwpLogo(exePath);
            if (uwpIcon != null) return uwpIcon;
        }

        try
        {
            var shinfo = new ShFileInfo();
            SHGetFileInfo(exePath, 0, ref shinfo, (uint)Marshal.SizeOf(shinfo), 0x100 /* SHGFI_ICON */ | 0x0 /* SHGFI_LARGEICON */);
            if (shinfo.hIcon == IntPtr.Zero) return null;
            try
            {
                var src = Imaging.CreateBitmapSourceFromHIcon(shinfo.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            finally
            {
                DestroyIcon(shinfo.hIcon);
            }
        }
        catch
        {
            return null;
        }
    }

    private static ImageSource? TryGetUwpLogo(string exePath)
    {
        try
        {
            var dir = Path.GetDirectoryName(exePath);
            if (string.IsNullOrEmpty(dir)) return null;

            var assetsDir = Path.Combine(dir, "Assets");
            if (!Directory.Exists(assetsDir)) return null;

            string? best = null;
            int bestScore = -1;
            foreach (var file in Directory.EnumerateFiles(assetsDir, "*.png", SearchOption.AllDirectories))
            {
                var name = Path.GetFileName(file);
                if (name.Contains("BadgeLogo", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("SplashScreen", StringComparison.OrdinalIgnoreCase))
                    continue;

                int score = 0;
                if (name.Contains("Square44x44Logo", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("AppList", StringComparison.OrdinalIgnoreCase))
                    score += 4;
                else if (name.Contains("Logo", StringComparison.OrdinalIgnoreCase))
                    score += 1;
                else
                    continue;

                if (name.Contains("targetsize-48", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("scale-200", StringComparison.OrdinalIgnoreCase))
                    score += 3;
                else if (name.Contains("targetsize-32", StringComparison.OrdinalIgnoreCase) ||
                         name.Contains("scale-150", StringComparison.OrdinalIgnoreCase))
                    score += 2;

                if (score > bestScore)
                {
                    bestScore = score;
                    best = file;
                }
            }

            if (best != null)
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = new Uri(best, UriKind.Absolute);
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
        }
        catch { }
        return null;
    }

    public static string GetProcessCommandLine(int pid)
    {
        IntPtr hProc = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (hProc == IntPtr.Zero) return "";
        try
        {
            int size = 4096;
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                int status = NtQueryInformationProcess(hProc, 60 /* ProcessCommandLineInformation */, buffer, size, out int returnLen);
                if (status == 0)
                {
                    var us = Marshal.PtrToStructure<UnicodeString>(buffer);
                    if (us.Buffer != IntPtr.Zero && us.Length > 0)
                        return Marshal.PtrToStringUni(us.Buffer, us.Length / 2) ?? "";
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch
        {
            // Ignore
        }
        finally
        {
            CloseHandle(hProc);
        }
        return "";
    }

    public static void LaunchOrFocus(PinnedApp app, IntPtr existingHwnd = default)
    {
        if (existingHwnd != IntPtr.Zero)
        {
            ForceForegroundWindow(existingHwnd);
            return;
        }

        try
        {
            bool hasDirectExe = !string.IsNullOrWhiteSpace(app.ExePath)
                && !app.ExePath.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase)
                && File.Exists(app.ExePath);

            if (!hasDirectExe && !string.IsNullOrWhiteSpace(app.Aumid))
            {
                AllowSetForegroundWindow(-1 /* ASFW_ANY */);
                Process.Start(new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{app.Aumid}")
                {
                    UseShellExecute = true
                });
                return;
            }

            if (app.ExePath.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase))
            {
                // UWP apps cannot be launched directly from WindowsApps\; use shell:AppsFolder via Get-StartApps
                var cleanName = app.Label.Replace(".Root", "", StringComparison.OrdinalIgnoreCase).Trim();
                var psiUwp = new ProcessStartInfo("powershell", $"-NoProfile -WindowStyle Hidden -Command \"$a = Get-StartApps | ? {{ $_.Name -like '*{cleanName}*' }} | select -First 1; if ($a) {{ Start-Process explorer.exe ('shell:AppsFolder\\' + $a.AppID) }}\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false
                };
                Process.Start(psiUwp);
                return;
            }

            var psi = new ProcessStartInfo
            {
                FileName = app.ExePath,
                Arguments = app.Args,
                UseShellExecute = true
            };
            if (!string.IsNullOrWhiteSpace(app.WorkingDir))
            {
                var expandedDir = Environment.ExpandEnvironmentVariables(app.WorkingDir);
                if (Directory.Exists(expandedDir))
                    psi.WorkingDirectory = expandedDir;
            }
            AllowSetForegroundWindow(-1 /* ASFW_ANY */);
            var proc = Process.Start(psi);
            if (proc != null)
            {
                _ = System.Threading.Tasks.Task.Run(() =>
                {
                    try
                    {
                        proc.WaitForInputIdle(1500);
                        for (int i = 0; i < 10 && proc.MainWindowHandle == IntPtr.Zero; i++)
                        {
                            System.Threading.Thread.Sleep(50);
                            proc.Refresh();
                        }
                        if (proc.MainWindowHandle != IntPtr.Zero)
                            ForceForegroundWindow(proc.MainWindowHandle);
                    }
                    catch { }
                });
            }
        }
        catch
        {
            // Ignore launch errors
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileInfo
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, ref ShFileInfo psfi, uint cbFileInfo, uint uFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr processHandle, int processInformationClass, IntPtr processInformation, int processInformationLength, out int returnLength);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    private static void ForceForegroundWindow(IntPtr hWnd)
    {
        if (IsIconic(hWnd))
            ShowWindow(hWnd, 9 /* SW_RESTORE */);
        else
            ShowWindow(hWnd, 5 /* SW_SHOW */);

        uint currentThread = GetCurrentThreadId();
        uint targetThread = GetWindowThreadProcessId(hWnd, out _);
        uint fgThread = 0;
        IntPtr fgWnd = GetForegroundWindow();
        if (fgWnd != IntPtr.Zero)
            fgThread = GetWindowThreadProcessId(fgWnd, out _);

        bool attachedFg = fgThread != 0 && fgThread != currentThread && AttachThreadInput(currentThread, fgThread, true);
        bool attachedTarget = targetThread != 0 && targetThread != currentThread && targetThread != fgThread && AttachThreadInput(currentThread, targetThread, true);
        try
        {
            BringWindowToTop(hWnd);
            SetForegroundWindow(hWnd);
        }
        finally
        {
            if (attachedTarget) AttachThreadInput(currentThread, targetThread, false);
            if (attachedFg) AttachThreadInput(currentThread, fgThread, false);
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int dwProcessId);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, [MarshalAs(UnmanagedType.Bool)] bool fAttach);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    public static ImageSource? GetIconForAumid(string aumid)
    {
        if (string.IsNullOrWhiteSpace(aumid)) return null;
        string cacheKey = "aumid:" + aumid;
        if (IconCache.TryGetValue(cacheKey, out var cached)) return cached;

        ImageSource? result = null;
        try
        {
            Guid shellItemGuid = new("43826d1e-e718-42ee-bc55-a1e261c37bfe"); // IShellItem
            int hr = SHCreateItemFromParsingName($"shell:AppsFolder\\{aumid}", IntPtr.Zero, ref shellItemGuid, out var item);
            if (hr == 0 && item is IShellItemImageFactory factory)
            {
                hr = factory.GetImage(new SIZE { cx = 48, cy = 48 }, 0x0 /* SIIGBF_RESIZETOFIT */, out IntPtr hBitmap);
                if (hr == 0 && hBitmap != IntPtr.Zero)
                {
                    try
                    {
                        var bmp = Imaging.CreateBitmapSourceFromHBitmap(
                            hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        bmp.Freeze();
                        result = bmp;
                    }
                    finally
                    {
                        DeleteObject(hBitmap);
                    }
                }
                Marshal.ReleaseComObject(item);
            }
        }
        catch { }

        if (result != null)
            IconCache[cacheKey] = result;
        return result;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE { public int cx; public int cy; }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(SIZE size, int flags, out IntPtr phbm);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
        IntPtr pbc,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out object ppv);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
}

