using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Taskbar;

public partial class LauncherWindow : Window
{
    private sealed class AppEntry : INotifyPropertyChanged
    {
        private ImageSource? _icon;
        public string Name { get; }
        public string Target { get; }
        public string Args { get; }
        public string Category { get; }
        public Action? OnExecute { get; }

        public ImageSource? Icon
        {
            get => _icon;
            set
            {
                if (_icon != value)
                {
                    _icon = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon)));
                }
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public AppEntry(string name, string target, string args = "", string category = "Apps", Action? onExecute = null)
        {
            Name = name;
            Target = target;
            Args = args;
            Category = category;
            OnExecute = onExecute;
        }

        public override string ToString() => Name;
    }

    private readonly List<AppEntry> _allEntries = new();
    private readonly List<string> _clipboardHistory = new();
    private const int MaxClipboardHistory = 20;
    private const int WmClipboardUpdate = 0x031D;

    private bool _isClosing;

    private void SafeClose()
    {
        if (_isClosing) return;
        _isClosing = true;
        Close();
    }

    public LauncherWindow()
    {
        InitializeComponent();
        Closing += (_, _) => _isClosing = true;
        Deactivated += (_, _) => SafeClose();
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
                AddClipboardFormatListener(hwnd);
            }
        };
        Closed += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
                RemoveClipboardFormatListener(hwnd);
        };
        new WindowInteropHelper(this).EnsureHandle();
        _ = PrewarmIndexAsync();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmClipboardUpdate)
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    var text = Clipboard.GetText()?.Trim();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        _clipboardHistory.Remove(text);
                        _clipboardHistory.Insert(0, text);
                        if (_clipboardHistory.Count > MaxClipboardHistory)
                            _clipboardHistory.RemoveAt(_clipboardHistory.Count - 1);
                    }
                }
            }
            catch { }
        }
        return IntPtr.Zero;
    }

    public void OpenLauncher()
    {
        if (IsVisible)
        {
            SafeClose();
            return;
        }

        Left = (SystemParameters.PrimaryScreenWidth - Width) / 2.0;
        Top = SystemParameters.PrimaryScreenHeight * 0.22;
        SearchBox.Text = "";
        PopulateBento();
        Filter("");
        Show();
        Activate();
        SearchBox.Focus();
    }

    private void PopulateBento()
    {
        var pinned = Taskbar.Services.PinnedAppsService.Load()
            .Select(p =>
            {
                var entry = new AppEntry(p.Label, p.ExePath, p.Args, "Pinned");
                _ = LoadEntryIconAsync(entry);
                return entry;
            })
            .ToList();
        PinnedList.ItemsSource = pinned;
        RefreshBentoLists();
    }

    private void RefreshBentoLists()
    {
        AllAppsList.ItemsSource = _allEntries.Where(e => e.Category == "Apps").ToList();
        RecentFilesList.ItemsSource = _allEntries.Where(e => e.Category == "Recent").ToList();
        SettingsList.ItemsSource = _allEntries.Where(e => e.Category == "Settings").ToList();
    }

    private async Task PrewarmIndexAsync()
    {
        var staticEntries = await Task.Run(BuildStaticEntries);
        _allEntries.Clear();
        _allEntries.AddRange(staticEntries);
        if (IsVisible && string.IsNullOrWhiteSpace(SearchBox.Text))
            RefreshBentoLists();

        await LoadStartAppsAsync();
        if (IsVisible && string.IsNullOrWhiteSpace(SearchBox.Text))
            RefreshBentoLists();

        // Preload icons off the UI thread so scrolling/filtering is instant
        await Task.Run(() =>
        {
            foreach (var entry in _allEntries.ToList())
            {
                var icon = ResolveEntryIcon(entry);
                if (icon is Freezable f && f.CanFreeze && !f.IsFrozen) f.Freeze();
                if (icon != null)
                    Dispatcher.BeginInvoke(() => entry.Icon = icon);
            }
        });
    }

    private static ImageSource? ResolveEntryIcon(AppEntry entry)
    {
        if (entry.Args.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase))
        {
            var aumid = entry.Args.Substring("shell:AppsFolder\\".Length).Trim();
            var uwpIcon = Taskbar.Services.PinnedAppsService.GetIconForAumid(aumid);
            if (uwpIcon != null) return uwpIcon;
        }
        return Taskbar.Services.PinnedAppsService.GetIcon(entry.Target);
    }

    private async Task LoadEntryIconAsync(AppEntry entry)
    {
        var icon = await Task.Run(() =>
        {
            var img = ResolveEntryIcon(entry);
            if (img is Freezable f && f.CanFreeze && !f.IsFrozen) f.Freeze();
            return img;
        });
        if (icon != null) entry.Icon = icon;
    }

    private static List<AppEntry> BuildStaticEntries()
    {
        var entries = new List<AppEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Settings pages
        (string name, string uri)[] settings =
        {
            ("Display", "ms-settings:display"),
            ("Sound", "ms-settings:sound"),
            ("Bluetooth", "ms-settings:bluetooth"),
            ("Wi-Fi", "ms-settings:network-wifi"),
            ("Personalization", "ms-settings:personalization"),
            ("Apps", "ms-settings:appsfeatures"),
            ("Windows Update", "ms-settings:windowsupdate"),
            ("Power & Battery", "ms-settings:powersleep")
        };
        foreach (var (name, uri) in settings)
        {
            if (seen.Add(name)) entries.Add(new AppEntry(name, uri, "", "Settings"));
        }

        // 2. Start Menu & Desktop Apps
        string[] appDirs =
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
        };

        foreach (var dir in appDirs)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*.lnk", SearchOption.AllDirectories))
                {
                    var name = Path.GetFileNameWithoutExtension(file);
                    if (seen.Add(name))
                        entries.Add(new AppEntry(name, file, "", "Apps"));
                }
            }
            catch { }
        }

        // 3. Recent Files (capped at 15 so they don't flood the list)
        var recentDir = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
        if (!string.IsNullOrEmpty(recentDir) && Directory.Exists(recentDir))
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(recentDir, "*.lnk").Take(15))
                {
                    var name = Path.GetFileNameWithoutExtension(file);
                    if (seen.Add(name))
                        entries.Add(new AppEntry(name, file, "", "Recent"));
                }
            }
            catch { }
        }

        entries.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return entries;
    }

    private async Task LoadStartAppsAsync()
    {
        var uwp = await Task.Run(() =>
        {
            var list = new List<AppEntry>();
            try
            {
                var psi = new ProcessStartInfo("powershell", "-NoProfile -Command \"Get-StartApps | ForEach-Object { $_.Name + '|' + $_.AppID }\"")
                {
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var p = Process.Start(psi);
                if (p != null)
                {
                    string output = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(4000);
                    foreach (var line in output.Split('\n'))
                    {
                        var parts = line.Trim().Split('|', 2);
                        if (parts.Length == 2 && !string.IsNullOrWhiteSpace(parts[0]) && !string.IsNullOrWhiteSpace(parts[1]))
                        {
                            list.Add(new AppEntry(parts[0].Trim(), "explorer.exe", $"shell:AppsFolder\\{parts[1].Trim()}"));
                        }
                    }
                }
            }
            catch
            {
                // Ignore
            }
            return list;
        });

        var seen = new HashSet<string>(_allEntries.Select(e => e.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var item in uwp)
        {
            if (seen.Add(item.Name))
                _allEntries.Add(item);
        }
        _allEntries.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
    }

    private void Filter(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            BentoGrid.Visibility = Visibility.Visible;
            ResultsList.Visibility = Visibility.Collapsed;
            return;
        }

        BentoGrid.Visibility = Visibility.Collapsed;
        ResultsList.Visibility = Visibility.Visible;

        var trimmed = query.Trim();
        if (trimmed.StartsWith(">"))
        {
            var bangMatches = BuildBangResults(trimmed);
            ResultsList.ItemsSource = bangMatches;
            if (bangMatches.Count > 0) ResultsList.SelectedIndex = 0;
            return;
        }

        var matches = _allEntries
            .Where(a => a.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            .OrderBy(a => a.Category == "Apps" ? 0 : (a.Category == "Recent" ? 1 : 2))
            .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .Take(25)
            .ToList();

        if (TryConvertUnits(trimmed, out var convResult))
        {
            matches.Insert(0, new AppEntry($"= {convResult}  (Enter to copy)", "", "", "Convert", () => CopyToClipboard(convResult)));
        }
        else if (TryConvertCurrency(trimmed, out var currResult))
        {
            matches.Insert(0, new AppEntry($"= {currResult}  (Enter to copy)", "", "", "Currency", () => CopyToClipboard(currResult)));
        }
        else if (TryEvaluateMath(trimmed, out var mathResult))
        {
            matches.Insert(0, new AppEntry($"= {mathResult}  (Enter to copy)", "", "", "Calc", () => CopyToClipboard(mathResult)));
        }

        ResultsList.ItemsSource = matches;
        if (matches.Count > 0) ResultsList.SelectedIndex = 0;
    }

    private static void CopyToClipboard(string text)
    {
        try { Clipboard.SetText(text); } catch { }
    }

    private List<AppEntry> BuildBangResults(string query)
    {
        var cmd = query.Substring(1).Trim();

        if (cmd.StartsWith("clip", StringComparison.OrdinalIgnoreCase) ||
            cmd.StartsWith("cb", StringComparison.OrdinalIgnoreCase))
        {
            var filter = cmd.Contains(' ') ? cmd[(cmd.IndexOf(' ') + 1)..].Trim() : "";
            var items = _clipboardHistory
                .Where(c => string.IsNullOrEmpty(filter) || c.Contains(filter, StringComparison.OrdinalIgnoreCase))
                .Select(c =>
                {
                    var preview = c.Replace("\r", "").Replace("\n", " ");
                    if (preview.Length > 72) preview = preview[..72] + "...";
                    return new AppEntry($"[Clip] {preview}", "", "", "Clipboard", () => CopyToClipboard(c));
                })
                .ToList();
            if (items.Count == 0)
                items.Add(new AppEntry("Clipboard history is empty", "", "", "Clipboard"));
            return items;
        }

        if (cmd.StartsWith("kill", StringComparison.OrdinalIgnoreCase))
        {
            var filter = cmd.Length > 4 ? cmd[4..].Trim() : "";
            return Process.GetProcesses()
                .Where(p => !string.IsNullOrEmpty(p.ProcessName) &&
                            (string.IsNullOrEmpty(filter) || p.ProcessName.Contains(filter, StringComparison.OrdinalIgnoreCase)))
                .GroupBy(p => p.ProcessName, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Take(20)
                .Select(g =>
                {
                    var procName = g.Key;
                    var count = g.Count();
                    var label = count > 1 ? $">kill {procName} ({count} instances)" : $">kill {procName}";
                    return new AppEntry(label, "", "", "Command", () =>
                    {
                        foreach (var proc in Process.GetProcessesByName(procName))
                        {
                            try { proc.Kill(); } catch { }
                            finally { proc.Dispose(); }
                        }
                    });
                })
                .ToList();
        }

        var commands = new List<AppEntry>
        {
            new(">sleep — Put PC to sleep", "", "", "Command", SleepSystem),
            new(">lock — Lock workstation", "", "", "Command", () => LockWorkStation()),
            new(">restart — Restart PC", "", "", "Command", () =>
            {
                App.CleanupShell();
                Process.Start(new ProcessStartInfo("shutdown", "/r /t 0") { CreateNoWindow = true, UseShellExecute = false });
            }),
            new(">shutdown — Shut down PC", "", "", "Command", () =>
            {
                App.CleanupShell();
                Process.Start(new ProcessStartInfo("shutdown", "/s /t 0") { CreateNoWindow = true, UseShellExecute = false });
            }),
            new(">wifi — Open Wi-Fi settings", "ms-settings:network-wifi", "", "Command"),
            new(">bt — Open Bluetooth settings", "ms-settings:bluetooth", "", "Command"),
            new(">clip — Show clipboard history", "", "", "Command", () =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    SearchBox.Text = ">clip ";
                    SearchBox.CaretIndex = SearchBox.Text.Length;
                });
            }),
            new(">kill <name> — Kill running process", "", "", "Command", () =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    SearchBox.Text = ">kill ";
                    SearchBox.CaretIndex = SearchBox.Text.Length;
                });
            })
        };

        if (string.IsNullOrEmpty(cmd)) return commands;
        return commands.Where(c => c.Name.Contains(cmd, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private void LaunchEntry(AppEntry? entry)
    {
        if (entry == null) return;
        if (entry.OnExecute != null)
        {
            bool keepOpen = entry.Name.StartsWith(">clip —", StringComparison.Ordinal) ||
                            entry.Name.StartsWith(">kill <", StringComparison.Ordinal);
            if (!keepOpen) SafeClose();
            try { entry.OnExecute(); } catch { }
            return;
        }
        SafeClose();
        try
        {
            Process.Start(new ProcessStartInfo(entry.Target, entry.Args) { UseShellExecute = true });
        }
        catch { }
    }

    private void LaunchSelected() => LaunchEntry(ResultsList.SelectedItem as AppEntry);

    private void AnyList_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBox lb && lb.SelectedItem is AppEntry entry)
        {
            LaunchEntry(entry);
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => Filter(SearchBox.Text);

    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            SafeClose();
        }
        else if (e.Key == Key.Enter)
        {
            LaunchSelected();
        }
        else if (e.Key == Key.Down && ResultsList.Items.Count > 0)
        {
            ResultsList.SelectedIndex = Math.Min(ResultsList.SelectedIndex + 1, ResultsList.Items.Count - 1);
        }
        else if (e.Key == Key.Up && ResultsList.Items.Count > 0)
        {
            ResultsList.SelectedIndex = Math.Max(ResultsList.SelectedIndex - 1, 0);
        }
    }

    private void ListBox_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is DependencyObject obj)
        {
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(obj); i++)
            {
                if (System.Windows.Media.VisualTreeHelper.GetChild(obj, i) is System.Windows.Controls.ScrollViewer sv)
                {
                    sv.ScrollToVerticalOffset(sv.VerticalOffset - (e.Delta / 120.0) * 28.0);
                    e.Handled = true;
                    return;
                }
            }
            if (System.Windows.Media.VisualTreeHelper.GetChildrenCount(obj) > 0 &&
                System.Windows.Media.VisualTreeHelper.GetChild(obj, 0) is System.Windows.Controls.Border b &&
                b.Child is System.Windows.Controls.ScrollViewer innerSv)
            {
                innerSv.ScrollToVerticalOffset(innerSv.VerticalOffset - (e.Delta / 120.0) * 28.0);
                e.Handled = true;
            }
        }
    }

    private void Sleep_Click(object sender, MouseButtonEventArgs e)
    {
        SafeClose();
        SleepSystem();
    }

    private static void SleepSystem()
    {
        EnableShutdownPrivilege();
        if (!SetSuspendState(false, true, false))
        {
            // Modern Standby (S0 Low Power Idle) fallback when SetSuspendState fails
            PostMessage((IntPtr)0xFFFF /* HWND_BROADCAST */, 0x0112 /* WM_SYSCOMMAND */, (IntPtr)0xF170 /* SC_MONITORPOWER */, (IntPtr)2);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private static void EnableShutdownPrivilege()
    {
        if (!OpenProcessToken(Process.GetCurrentProcess().Handle, 0x0020 | 0x0008 /* TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY */, out IntPtr token))
            return;
        try
        {
            if (LookupPrivilegeValue(null, "SeShutdownPrivilege", out LUID luid))
            {
                var tp = new TOKEN_PRIVILEGES
                {
                    PrivilegeCount = 1,
                    Luid = luid,
                    Attributes = 0x00000002 /* SE_PRIVILEGE_ENABLED */
                };
                AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
            }
        }
        finally
        {
            CloseHandle(token);
        }
    }

    [DllImport("powrprof.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool SetSuspendState(
        [MarshalAs(UnmanagedType.U1)] bool hibernate,
        [MarshalAs(UnmanagedType.U1)] bool forceCritical,
        [MarshalAs(UnmanagedType.U1)] bool disableWakeEvent);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValue(string? lpSystemName, string lpName, out LUID lpLuid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(IntPtr tokenHandle, [MarshalAs(UnmanagedType.Bool)] bool disableAllPrivileges, ref TOKEN_PRIVILEGES newState, uint bufferLength, IntPtr previousState, IntPtr returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID Luid;
        public uint Attributes;
    }

    private void Restart_Click(object sender, MouseButtonEventArgs e)
    {
        App.CleanupShell();
        Process.Start(new ProcessStartInfo("shutdown", "/r /t 0") { CreateNoWindow = true, UseShellExecute = false });
    }

    private void Shutdown_Click(object sender, MouseButtonEventArgs e)
    {
        App.CleanupShell();
        Process.Start(new ProcessStartInfo("shutdown", "/s /t 0") { CreateNoWindow = true, UseShellExecute = false });
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockWorkStation();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    private static bool TryConvertUnits(string input, out string formatted)
    {
        formatted = "";
        var m = System.Text.RegularExpressions.Regex.Match(
            input.Trim(),
            @"^(-?\d+(?:\.\d+)?)\s*([a-zA-Z]+)\s+(?:to|in)\s+([a-zA-Z]+)$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!m.Success) return false;
        if (!double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
            return false;

        string from = m.Groups[2].Value.ToLowerInvariant();
        string to = m.Groups[3].Value.ToLowerInvariant();

        // Temperature
        if (IsTemp(from) && IsTemp(to))
        {
            string nf = NormalizeTemp(from);
            string nt = NormalizeTemp(to);
            double c = nf switch { "f" => (val - 32) * 5.0 / 9.0, "k" => val - 273.15, _ => val };
            double res = nt switch { "f" => c * 9.0 / 5.0 + 32, "k" => c + 273.15, _ => c };
            formatted = $"{Math.Round(res, 4).ToString(CultureInfo.InvariantCulture)} {nt.ToUpperInvariant()}";
            return true;
        }

        // Factor-based categories
        if (TryGetFactor(from, out var cat1, out var f1) && TryGetFactor(to, out var cat2, out var f2) && cat1 == cat2)
        {
            double res = val * f1 / f2;
            formatted = $"{Math.Round(res, 6).ToString(CultureInfo.InvariantCulture)} {to}";
            return true;
        }

        return false;
    }

    private static bool IsTemp(string u) => u is "c" or "celsius" or "f" or "fahrenheit" or "k" or "kelvin";

    private static string NormalizeTemp(string u) => u switch
    {
        "celsius" => "c",
        "fahrenheit" => "f",
        "kelvin" => "k",
        _ => u
    };

    private static bool TryGetFactor(string u, out string category, out double factorToBase)
    {
        switch (u)
        {
            case "mm": case "millimeter": case "millimeters": category = "len"; factorToBase = 0.001; return true;
            case "cm": case "centimeter": case "centimeters": category = "len"; factorToBase = 0.01; return true;
            case "m": case "meter": case "meters": category = "len"; factorToBase = 1.0; return true;
            case "km": case "kilometer": case "kilometers": category = "len"; factorToBase = 1000.0; return true;
            case "in": case "inch": case "inches": category = "len"; factorToBase = 0.0254; return true;
            case "ft": case "foot": case "feet": category = "len"; factorToBase = 0.3048; return true;
            case "yd": case "yard": case "yards": category = "len"; factorToBase = 0.9144; return true;
            case "mi": case "mile": case "miles": category = "len"; factorToBase = 1609.344; return true;

            case "mg": case "milligram": case "milligrams": category = "mass"; factorToBase = 0.001; return true;
            case "g": case "gram": case "grams": category = "mass"; factorToBase = 1.0; return true;
            case "kg": case "kilogram": case "kilograms": category = "mass"; factorToBase = 1000.0; return true;
            case "oz": case "ounce": case "ounces": category = "mass"; factorToBase = 28.349523125; return true;
            case "lb": case "lbs": case "pound": case "pounds": category = "mass"; factorToBase = 453.59237; return true;

            case "b": case "byte": case "bytes": category = "data"; factorToBase = 1.0; return true;
            case "kb": category = "data"; factorToBase = 1024.0; return true;
            case "mb": category = "data"; factorToBase = 1024.0 * 1024.0; return true;
            case "gb": category = "data"; factorToBase = 1024.0 * 1024.0 * 1024.0; return true;
            case "tb": category = "data"; factorToBase = 1024.0 * 1024.0 * 1024.0 * 1024.0; return true;

            case "s": case "sec": case "second": case "seconds": category = "time"; factorToBase = 1.0; return true;
            case "min": case "minute": case "minutes": category = "time"; factorToBase = 60.0; return true;
            case "h": case "hr": case "hour": case "hours": category = "time"; factorToBase = 3600.0; return true;
            case "d": case "day": case "days": category = "time"; factorToBase = 86400.0; return true;

            default: category = ""; factorToBase = 0; return false;
        }
    }

    private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(4) };
    private static Dictionary<string, double> _currencyRates = new(StringComparer.OrdinalIgnoreCase)
    {
        ["USD"] = 1.0, ["EUR"] = 0.92, ["GBP"] = 0.79, ["PKR"] = 278.5,
        ["INR"] = 84.0, ["JPY"] = 154.0, ["CAD"] = 1.39, ["AUD"] = 1.53,
        ["AED"] = 3.67, ["SAR"] = 3.75, ["CNY"] = 7.24, ["CHF"] = 0.88
    };
    private static DateTime _ratesFetchedUtc = DateTime.MinValue;
    private static bool _ratesFetching;

    private bool TryConvertCurrency(string input, out string formatted)
    {
        formatted = "";
        var m = System.Text.RegularExpressions.Regex.Match(
            input.Trim(),
            @"^(-?\d+(?:\.\d+)?)\s*([a-zA-Z]{3})\s+(?:to|in)\s+([a-zA-Z]{3})$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!m.Success) return false;
        if (!double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
            return false;

        string from = m.Groups[2].Value.ToUpperInvariant();
        string to = m.Groups[3].Value.ToUpperInvariant();

        if ((DateTime.UtcNow - _ratesFetchedUtc).TotalHours >= 6 && !_ratesFetching)
            _ = RefreshCurrencyRatesAsync();

        if (_currencyRates.TryGetValue(from, out double rFrom) &&
            _currencyRates.TryGetValue(to, out double rTo) && rFrom > 0)
        {
            double res = val / rFrom * rTo;
            formatted = $"{Math.Round(res, 2).ToString(CultureInfo.InvariantCulture)} {to}";
            return true;
        }
        return false;
    }

    private async Task RefreshCurrencyRatesAsync()
    {
        _ratesFetching = true;
        try
        {
            var json = await _http.GetStringAsync("https://open.er-api.com/v6/latest/USD");
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("rates", out var ratesEl))
            {
                var next = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                foreach (var prop in ratesEl.EnumerateObject())
                {
                    if (prop.Value.TryGetDouble(out double rate))
                        next[prop.Name] = rate;
                }
                if (next.Count > 0)
                {
                    _currencyRates = next;
                    _ratesFetchedUtc = DateTime.UtcNow;
                    await Dispatcher.BeginInvoke(() =>
                    {
                        if (IsVisible && !string.IsNullOrWhiteSpace(SearchBox.Text))
                            Filter(SearchBox.Text);
                    });
                }
            }
        }
        catch { }
        finally { _ratesFetching = false; }
    }

    private static bool TryEvaluateMath(string input, out string formatted)
    {
        formatted = "";
        if (!input.Any(c => c is '+' or '-' or '*' or '/' or '%' or '^' or '('))
            return false;

        try
        {
            int pos = 0;
            double result = ParseExpr(input, ref pos);
            SkipWs(input, ref pos);
            if (pos != input.Length || double.IsNaN(result) || double.IsInfinity(result))
                return false;
            formatted = Math.Round(result, 8).ToString(CultureInfo.InvariantCulture);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void SkipWs(string s, ref int pos)
    {
        while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++;
    }

    private static double ParseExpr(string s, ref int pos)
    {
        double left = ParseTerm(s, ref pos);
        while (true)
        {
            SkipWs(s, ref pos);
            if (pos < s.Length && s[pos] == '+') { pos++; left += ParseTerm(s, ref pos); }
            else if (pos < s.Length && s[pos] == '-') { pos++; left -= ParseTerm(s, ref pos); }
            else break;
        }
        return left;
    }

    private static double ParseTerm(string s, ref int pos)
    {
        double left = ParsePower(s, ref pos);
        while (true)
        {
            SkipWs(s, ref pos);
            if (pos < s.Length && s[pos] == '*') { pos++; left *= ParsePower(s, ref pos); }
            else if (pos < s.Length && s[pos] == '/') { pos++; left /= ParsePower(s, ref pos); }
            else if (pos < s.Length && s[pos] == '%') { pos++; left %= ParsePower(s, ref pos); }
            else break;
        }
        return left;
    }

    private static double ParsePower(string s, ref int pos)
    {
        double baseVal = ParseUnary(s, ref pos);
        SkipWs(s, ref pos);
        if (pos < s.Length && s[pos] == '^')
        {
            pos++;
            return Math.Pow(baseVal, ParsePower(s, ref pos));
        }
        return baseVal;
    }

    private static double ParseUnary(string s, ref int pos)
    {
        SkipWs(s, ref pos);
        if (pos < s.Length && s[pos] == '-') { pos++; return -ParseUnary(s, ref pos); }
        if (pos < s.Length && s[pos] == '+') { pos++; return ParseUnary(s, ref pos); }
        return ParsePrimary(s, ref pos);
    }

    private static double ParsePrimary(string s, ref int pos)
    {
        SkipWs(s, ref pos);
        if (pos < s.Length && s[pos] == '(')
        {
            pos++;
            double val = ParseExpr(s, ref pos);
            SkipWs(s, ref pos);
            if (pos >= s.Length || s[pos] != ')') throw new FormatException();
            pos++;
            return val;
        }

        if (pos < s.Length && char.IsLetter(s[pos]))
        {
            int start = pos;
            while (pos < s.Length && char.IsLetter(s[pos])) pos++;
            string ident = s[start..pos].ToLowerInvariant();
            if (ident == "pi") return Math.PI;
            if (ident == "e") return Math.E;
            SkipWs(s, ref pos);
            if (pos >= s.Length || s[pos] != '(') throw new FormatException();
            pos++;
            double arg = ParseExpr(s, ref pos);
            SkipWs(s, ref pos);
            if (pos >= s.Length || s[pos] != ')') throw new FormatException();
            pos++;
            return ident switch
            {
                "sqrt" => Math.Sqrt(arg),
                "abs" => Math.Abs(arg),
                "sin" => Math.Sin(arg),
                "cos" => Math.Cos(arg),
                "tan" => Math.Tan(arg),
                "log" => Math.Log10(arg),
                "ln" => Math.Log(arg),
                "round" => Math.Round(arg),
                _ => throw new FormatException()
            };
        }

        int numStart = pos;
        while (pos < s.Length && (char.IsDigit(s[pos]) || s[pos] == '.')) pos++;
        if (pos == numStart) throw new FormatException();
        return double.Parse(s[numStart..pos], CultureInfo.InvariantCulture);
    }
}
