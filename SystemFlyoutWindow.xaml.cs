using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Taskbar.Services;

namespace Taskbar;

public enum SystemFlyoutTab
{
    Brightness,
    Battery,
    Wifi,
    Bluetooth
}

public partial class SystemFlyoutWindow : Window
{
    private bool _suppressBrightnessEvent;
    private SystemFlyoutTab _currentTab;
    private DateTime _lastDeactivatedUtc = DateTime.MinValue;

    public SystemFlyoutWindow()
    {
        InitializeComponent();
        Closing += (_, _) => _isClosing = true;
    }

    private bool _isClosing;

    private void SafeClose()
    {
        if (_isClosing) return;
        _isClosing = true;
        Close();
    }

    public void ToggleTab(SystemFlyoutTab tab, Window ownerPill)
    {
        if ((IsVisible || (DateTime.UtcNow - _lastDeactivatedUtc).TotalMilliseconds < 250) && _currentTab == tab)
        {
            SafeClose();
            return;
        }
        ShowTab(tab, ownerPill);
    }

    public async void ShowTab(SystemFlyoutTab tab, Window ownerPill)
    {
        _currentTab = tab;
        BrightnessPanel.Visibility = tab == SystemFlyoutTab.Brightness ? Visibility.Visible : Visibility.Collapsed;
        BatteryPanel.Visibility = tab == SystemFlyoutTab.Battery ? Visibility.Visible : Visibility.Collapsed;
        WifiPanel.Visibility = tab == SystemFlyoutTab.Wifi ? Visibility.Visible : Visibility.Collapsed;
        BluetoothPanel.Visibility = tab == SystemFlyoutTab.Bluetooth ? Visibility.Visible : Visibility.Collapsed;

        HeaderTitle.Text = tab switch
        {
            SystemFlyoutTab.Brightness => "Display & Brightness",
            SystemFlyoutTab.Battery => "Battery & Power",
            SystemFlyoutTab.Wifi => "Wi-Fi Networks",
            SystemFlyoutTab.Bluetooth => "Bluetooth",
            _ => "System"
        };
        HeaderSubtitle.Text = "";

        PositionAbovePill(ownerPill);
        if (!IsVisible) Show();
        Activate();

        switch (tab)
        {
            case SystemFlyoutTab.Brightness:
                await LoadBrightnessAsync();
                break;
            case SystemFlyoutTab.Battery:
                await LoadBatteryAsync();
                break;
            case SystemFlyoutTab.Wifi:
                await LoadWifiAsync();
                break;
            case SystemFlyoutTab.Bluetooth:
                await LoadBluetoothAsync();
                break;
        }
    }

    private void PositionAbovePill(Window ownerPill)
    {
        double screenW = SystemParameters.PrimaryScreenWidth;
        double screenH = SystemParameters.PrimaryScreenHeight;
        Left = Math.Max(12, screenW - Width - 16);
        Top = Math.Max(12, screenH - 340);
        if (ownerPill != null && ownerPill.IsVisible)
        {
            Top = Math.Max(12, ownerPill.Top - 280);
        }
    }

    private async System.Threading.Tasks.Task LoadBrightnessAsync()
    {
        var snap = await BrightnessService.ReadAsync();
        _suppressBrightnessEvent = true;
        BrightnessSlider.IsEnabled = snap.IsSupported;
        BrightnessSlider.Value = snap.Percent;
        BrightnessValueText.Text = snap.IsSupported ? $"{snap.Percent}%" : "N/A";
        BrightnessUnsupportedText.Visibility = snap.IsSupported ? Visibility.Collapsed : Visibility.Visible;
        UpdateNightLightUi(snap.NightLightOn);
        _suppressBrightnessEvent = false;
    }

    private void UpdateNightLightUi(bool isOn)
    {
        NightLightStateText.Text = isOn ? "On" : "Off";
        NightLightStateText.Foreground = isOn
            ? new SolidColorBrush(Color.FromRgb(0x4A, 0x90, 0xE2))
            : new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
    }

    private void BrightnessSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressBrightnessEvent || !IsLoaded || BrightnessValueText == null) return;
        int val = (int)Math.Round(e.NewValue);
        BrightnessValueText.Text = $"{val}%";
        _ = BrightnessService.SetBrightnessAsync(val);
    }

    private async void NightLightBtn_Click(object sender, MouseButtonEventArgs e)
    {
        bool next = await BrightnessService.ToggleNightLightAsync();
        UpdateNightLightUi(next);
    }

    private async System.Threading.Tasks.Task LoadBatteryAsync()
    {
        var snap = await BatteryService.GetDetailsAsync();
        BatteryPercentText.Text = snap.HasBattery ? $"{snap.Percent}%" : "AC";
        BatteryTimeText.Text = snap.TimeRemainingText;
        BatterySaverBadge.Visibility = snap.IsBatterySaver ? Visibility.Visible : Visibility.Collapsed;
        HighlightPowerMode(snap.ActiveMode);
    }

    private void HighlightPowerMode(PowerModeKind active)
    {
        var activeBrush = new SolidColorBrush(Color.FromArgb(0x45, 0x4A, 0x90, 0xE2));
        var normalBrush = new SolidColorBrush(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF));
        ModeSaverBtn.Background = active == PowerModeKind.PowerSaver ? activeBrush : normalBrush;
        ModeBalancedBtn.Background = active == PowerModeKind.Balanced ? activeBrush : normalBrush;
        ModePerfBtn.Background = active == PowerModeKind.HighPerformance ? activeBrush : normalBrush;
    }

    private async void ModeSaver_Click(object sender, MouseButtonEventArgs e)
    {
        await BatteryService.SetPowerModeAsync(PowerModeKind.PowerSaver);
        HighlightPowerMode(PowerModeKind.PowerSaver);
    }

    private async void ModeBalanced_Click(object sender, MouseButtonEventArgs e)
    {
        await BatteryService.SetPowerModeAsync(PowerModeKind.Balanced);
        HighlightPowerMode(PowerModeKind.Balanced);
    }

    private async void ModePerf_Click(object sender, MouseButtonEventArgs e)
    {
        await BatteryService.SetPowerModeAsync(PowerModeKind.HighPerformance);
        HighlightPowerMode(PowerModeKind.HighPerformance);
    }

    private string? _pendingWifiSsid;

    private async System.Threading.Tasks.Task LoadWifiAsync(bool clearList = true)
    {
        if (clearList)
        {
            WifiEmptyText.Text = "Scanning networks...";
            WifiEmptyText.Visibility = Visibility.Visible;
            WifiList.ItemsSource = null;
        }
        else
        {
            HeaderSubtitle.Text = "Scanning...";
        }

        var nets = await WifiService.ScanAsync();
        HeaderSubtitle.Text = "";
        if (nets.Count == 0)
        {
            WifiEmptyText.Text = "No Wi-Fi networks found.";
            WifiEmptyText.Visibility = Visibility.Visible;
            return;
        }

        WifiEmptyText.Visibility = Visibility.Collapsed;
        WifiList.ItemsSource = nets.Select(n => new WifiRowVm(
            n.Ssid,
            n.IsConnected ? "Connected (click to disconnect)" : (n.IsSecured ? "Secured" : "Open"),
            new string('▂', Math.Clamp(n.SignalBars, 1, 4)) + (n.IsSecured ? " 🔒" : ""),
            n.IsConnected)).ToList();
    }

    private async void WifiItem_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border { Tag: WifiRowVm row }) return;
        WifiPasswordPanel.Visibility = Visibility.Collapsed;

        if (row.IsConnected)
        {
            HeaderSubtitle.Text = "Disconnecting...";
            await WifiService.DisconnectAsync();
            await LoadWifiAsync(clearList: false);
            return;
        }

        HeaderSubtitle.Text = $"Connecting to {row.Ssid}...";
        var res = await WifiService.ConnectAsync(row.Ssid);
        if (res.Success)
        {
            await LoadWifiAsync(clearList: false);
        }
        else if (res.NeedsPassword)
        {
            HeaderSubtitle.Text = "";
            _pendingWifiSsid = row.Ssid;
            WifiPasswordPrompt.Text = $"Password for {row.Ssid}";
            WifiPasswordBox.Password = "";
            WifiPasswordPanel.Visibility = Visibility.Visible;
            WifiPasswordBox.Focus();
        }
        else
        {
            HeaderSubtitle.Text = res.ErrorMessage;
        }
    }

    private async void WifiPasswordConnect_Click(object sender, MouseButtonEventArgs e)
    {
        await SubmitWifiPasswordAsync();
    }

    private async void WifiPasswordBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            await SubmitWifiPasswordAsync();
    }

    private async System.Threading.Tasks.Task SubmitWifiPasswordAsync()
    {
        if (string.IsNullOrEmpty(_pendingWifiSsid)) return;
        string ssid = _pendingWifiSsid;
        string pwd = WifiPasswordBox.Password;
        HeaderSubtitle.Text = $"Connecting to {ssid}...";
        var res = await WifiService.ConnectAsync(ssid, pwd);
        if (res.Success)
        {
            WifiPasswordPanel.Visibility = Visibility.Collapsed;
            _pendingWifiSsid = null;
            await LoadWifiAsync(clearList: false);
        }
        else
        {
            HeaderSubtitle.Text = res.ErrorMessage;
        }
    }

    private void WifiPasswordCancel_Click(object sender, MouseButtonEventArgs e)
    {
        WifiPasswordPanel.Visibility = Visibility.Collapsed;
        _pendingWifiSsid = null;
    }

    private void FlyoutScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is ScrollViewer sv)
        {
            sv.ScrollToVerticalOffset(sv.VerticalOffset - (e.Delta / 120.0) * 28.0);
            e.Handled = true;
        }
    }

    private async void WifiRefresh_Click(object sender, MouseButtonEventArgs e)
    {
        await LoadWifiAsync(clearList: false);
    }

    private async System.Threading.Tasks.Task LoadBluetoothAsync()
    {
        var status = await BluetoothService.GetStatusAsync();
        BtRadioStateText.Text = status.IsOn ? "On" : "Off";
        BtRadioStateText.Foreground = status.IsOn
            ? new SolidColorBrush(Color.FromRgb(0x4A, 0x90, 0xE2))
            : new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));

        var devices = await BluetoothService.GetPairedDevicesAsync();
        BtEmptyText.Visibility = devices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        BtDeviceList.ItemsSource = devices.Select(d => new BtRowVm(
            d.Name,
            d.IsConnected ? "Connected" : "Paired",
            d.IsConnected
                ? new SolidColorBrush(Color.FromRgb(0x4A, 0x90, 0xE2))
                : new SolidColorBrush(Color.FromArgb(0x88, 0xFF, 0xFF, 0xFF)))).ToList();
    }

    private async void BtToggle_Click(object sender, MouseButtonEventArgs e)
    {
        await BluetoothService.ToggleAsync();
        await LoadBluetoothAsync();
    }

    private void BtSettings_Click(object sender, MouseButtonEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true });
            SafeClose();
        }
        catch { }
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        _lastDeactivatedUtc = DateTime.UtcNow;
        SafeClose();
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
            SafeClose();
    }

    private sealed record WifiRowVm(string Ssid, string StatusText, string SignalText, bool IsConnected);
    private sealed record BtRowVm(string Name, string StatusText, Brush StatusBrush);
}

