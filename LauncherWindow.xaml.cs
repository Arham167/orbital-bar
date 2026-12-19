using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Taskbar;

public partial class LauncherWindow : Window
{
    private sealed record AppEntry(string Name, string Target, string Args = "", string Category = "Apps")
    {
        public System.Windows.Media.ImageSource? Icon => Taskbar.Services.PinnedAppsService.GetIcon(Target);
        public override string ToString() => Name;
    }

    private readonly List<AppEntry> _allEntries = new();

    public LauncherWindow()
    {
        InitializeComponent();
        Deactivated += (_, _) => Hide();
        LoadStaticEntries();
        _ = LoadStartAppsAsync();
    }

    public void OpenLauncher()
    {
        if (IsVisible)
        {
            Hide();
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
            .Select(p => new AppEntry(p.Label, p.ExePath, p.Args, "Pinned"))
            .ToList();
        PinnedList.ItemsSource = pinned;
        AllAppsList.ItemsSource = _allEntries.Where(e => e.Category == "Apps").ToList();
        RecentFilesList.ItemsSource = _allEntries.Where(e => e.Category == "Recent").ToList();
        SettingsList.ItemsSource = _allEntries.Where(e => e.Category == "Settings").ToList();
    }

    private void LoadStaticEntries()
    {
        _allEntries.Clear();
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
            if (seen.Add(name)) _allEntries.Add(new AppEntry(name, uri, "", "Settings"));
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
                        _allEntries.Add(new AppEntry(name, file, "", "Apps"));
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
                        _allEntries.Add(new AppEntry(name, file, "", "Recent"));
                }
            }
            catch { }
        }

        _allEntries.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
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

        var matches = _allEntries
            .Where(a => a.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(a => a.Category == "Apps" ? 0 : (a.Category == "Recent" ? 1 : 2))
            .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .Take(25)
            .ToList();

        ResultsList.ItemsSource = matches;
        if (matches.Count > 0) ResultsList.SelectedIndex = 0;
    }

    private void LaunchEntry(AppEntry? entry)
    {
        if (entry == null) return;
        Hide();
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
            Hide();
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
        Hide();
        SetSuspendState(false, true, false);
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

    [System.Runtime.InteropServices.DllImport("powrprof.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);
}
