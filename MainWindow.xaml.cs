using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Taskbar.Services;

namespace Taskbar;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _clockTimer;
    private readonly DispatcherTimer _statsTimer;
    private readonly DispatcherTimer _hoverTimer;
    private readonly SystemStatsService _statsService = new();
    private readonly LauncherWindow _launcherWindow = new();
    private DateTime _lastHoverTime = DateTime.MinValue;
    private DateTime _lastNetCheck = DateTime.MinValue;
    private bool _isShown;
    private double _dpiScaleX = 1.0;
    private double _dpiScaleY = 1.0;
    private int _screenHeightPx;
    private DateTime? _edgeEnterTime;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        SizeChanged += (_, _) => UpdatePosition();

        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += (_, _) => UpdateClock();
        _clockTimer.Start();
        UpdateClock();

        _statsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _statsTimer.Tick += (_, _) => UpdateStats();
        _statsTimer.Start();
        UpdateStats();

        _hoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        _hoverTimer.Tick += (_, _) => CheckHover();
        _hoverTimer.Start();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        MaxWidth = Math.Max(480, SystemParameters.WorkArea.Width - 24);
        UpdatePosition();

        var screenWidth = SystemParameters.PrimaryScreenWidth;
        var screenHeight = SystemParameters.PrimaryScreenHeight;

        var source = PresentationSource.FromVisual(this);
        _dpiScaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        _dpiScaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        int w = (int)Math.Ceiling(screenWidth * _dpiScaleX);
        _screenHeightPx = (int)Math.Ceiling(screenHeight * _dpiScaleY);
        App.AppBarManager.SetFullScreenWorkArea(w, _screenHeightPx);

        Hide();
    }

    private void UpdatePosition()
    {
        var w = ActualWidth > 0 ? ActualWidth : Width;
        var h = ActualHeight > 0 ? ActualHeight : Height;
        Left = (SystemParameters.PrimaryScreenWidth - w) / 2.0;
        Top = SystemParameters.PrimaryScreenHeight - h - 10;
    }

    private void CheckHover()
    {
        if (!GetCursorPos(out var pt)) return;

        bool atBottomEdge = pt.Y >= _screenHeightPx - 4;
        bool insidePill = IsVisible &&
            pt.X >= Left * _dpiScaleX && pt.X <= (Left + Width) * _dpiScaleX &&
            pt.Y >= Top * _dpiScaleY && pt.Y <= (Top + Height) * _dpiScaleY;

        if (atBottomEdge || insidePill || StatsPopup.IsOpen || MediaPopup.IsOpen)
        {
            _lastHoverTime = DateTime.UtcNow;
            if (!_isShown)
            {
                _edgeEnterTime ??= DateTime.UtcNow;
                if ((DateTime.UtcNow - _edgeEnterTime.Value).TotalMilliseconds >= Services.ConfigService.Current.PillRevealDelayMs)
                {
                    AnimateShow();
                }
            }
        }
        else
        {
            _edgeEnterTime = null;
            if (_isShown && (DateTime.UtcNow - _lastHoverTime).TotalMilliseconds > Services.ConfigService.Current.PillHideDelayMs)
            {
                AnimateHide();
            }
        }
    }

    private void AnimateShow()
    {
        _isShown = true;
        if (!IsVisible) Show();

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(200);

        PillBorder.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, dur) { EasingFunction = ease });
        PillTranslate.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, new DoubleAnimation(0, dur) { EasingFunction = ease });
    }

    private void AnimateHide()
    {
        _isShown = false;
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var dur = TimeSpan.FromMilliseconds(160);

        var fadeOut = new DoubleAnimation(0.0, dur) { EasingFunction = ease };
        fadeOut.Completed += (_, _) =>
        {
            if (!_isShown) Hide();
        };

        PillBorder.BeginAnimation(OpacityProperty, fadeOut);
        PillTranslate.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, new DoubleAnimation(24, dur) { EasingFunction = ease });
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    private void UpdateClock()
    {
        ClockText.Text = DateTime.Now.ToString("ddd, MMM d  •  HH:mm");
    }

    private void UpdateStats()
    {
        var s = _statsService.Read();
        CompactStatsText.Text = $"CPU {s.CpuPercent}%";
        PopupCpuText.Text = $"CPU: {s.CpuPercent}%";
        PopupRamText.Text = $"RAM: {s.RamUsedGb:F1} / {s.RamTotalGb:F0} GB ({s.RamPercent}%)";
        PopupDiskText.Text = $"Disk: {s.DiskFreeGb:F0} / {s.DiskTotalGb:F0} GB free";

        var vol = VolumeService.Read();
        VolumeText.Text = vol.IsMuted ? "Muted" : $"Vol {vol.Percent}%";

        var bat = BatteryService.Read();
        BatteryText.Text = bat.HasBattery
            ? (bat.IsCharging ? $"⚡ {bat.Percent}%" : $"🔋 {bat.Percent}%")
            : "🔌 AC";

        if ((DateTime.UtcNow - _lastNetCheck).TotalSeconds >= 15)
        {
            _lastNetCheck = DateTime.UtcNow;
            var ssid = MediaService.GetWifiStatusText();
            WifiText.Text = ssid == "No Net" ? "✕ No Net" : $"📶 {ssid}";
            _ = UpdateBluetoothAsync();
        }

        var media = MediaService.ReadActiveMedia();
        MediaText.Text = media.IsPlaying ? $"⏯ {media.Title}" : "▶ Media";
        MediaFlyoutTitle.Text = media.IsPlaying ? media.Title : "No Media Playing";
    }

    private async System.Threading.Tasks.Task UpdateBluetoothAsync()
    {
        var bt = await BluetoothService.GetStatusAsync();
        BtText.Text = bt.IsOn ? $"🔵 {bt.Label}" : $"○ {bt.Label}";
    }

    private void ClockText_Click(object sender, MouseButtonEventArgs e)
    {
        // Win + N opens the Windows 11 Notification Center + Calendar flyout
        keybd_event(0x5B /* VK_LWIN */, 0, 0, UIntPtr.Zero);
        keybd_event(0x4E /* N */, 0, 0, UIntPtr.Zero);
        keybd_event(0x4E, 0, 0x0002, UIntPtr.Zero);
        keybd_event(0x5B, 0, 0x0002, UIntPtr.Zero);
    }

    private void WifiText_Click(object sender, MouseButtonEventArgs e)
    {
        // Win + A toggles Windows 11 Quick Settings (Wi-Fi, Bluetooth, etc.)
        keybd_event(0x5B /* VK_LWIN */, 0, 0, UIntPtr.Zero);
        keybd_event(0x41 /* A */, 0, 0, UIntPtr.Zero);
        keybd_event(0x41, 0, 0x0002, UIntPtr.Zero);
        keybd_event(0x5B, 0, 0x0002, UIntPtr.Zero);
    }

    private void BatteryText_Click(object sender, MouseButtonEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:batterysaver") { UseShellExecute = true });
        }
        catch
        {
            // Ignore
        }
    }

    private async void BtText_Click(object sender, MouseButtonEventArgs e)
    {
        await BluetoothService.ToggleAsync();
        await UpdateBluetoothAsync();
    }

    private void MediaPill_Click(object sender, MouseButtonEventArgs e)
    {
        MediaService.TogglePlayPause();
    }

    private void MediaPill_RightClick(object sender, MouseButtonEventArgs e)
    {
        MediaPopup.IsOpen = !MediaPopup.IsOpen;
    }

    private void MediaPrev_Click(object sender, MouseButtonEventArgs e) => MediaService.PrevTrack();

    private void MediaNext_Click(object sender, MouseButtonEventArgs e) => MediaService.NextTrack();

    private void VolumePill_Click(object sender, MouseButtonEventArgs e)
    {
        VolumeService.ToggleMute();
        UpdateStats();
    }

    private void VolumeDown_Click(object sender, MouseButtonEventArgs e)
    {
        VolumeService.AdjustVolume(-0.05f);
        UpdateStats();
    }

    private void VolumeUp_Click(object sender, MouseButtonEventArgs e)
    {
        VolumeService.AdjustVolume(0.05f);
        UpdateStats();
    }

    private void StatsPill_MouseEnter(object sender, MouseEventArgs e) => StatsPopup.IsOpen = true;

    private void StatsPill_MouseLeave(object sender, MouseEventArgs e) => StatsPopup.IsOpen = false;

    private void StatsPill_Click(object sender, MouseButtonEventArgs e)
    {
        StatsPopup.IsOpen = false;
        // Ctrl + Shift + Esc opens Task Manager cleanly without UAC issues
        keybd_event(0x11 /* Ctrl */, 0, 0, UIntPtr.Zero);
        keybd_event(0x10 /* Shift */, 0, 0, UIntPtr.Zero);
        keybd_event(0x1B /* Esc */, 0, 0, UIntPtr.Zero);
        keybd_event(0x1B, 0, 0x0002, UIntPtr.Zero);
        keybd_event(0x10, 0, 0x0002, UIntPtr.Zero);
        keybd_event(0x11, 0, 0x0002, UIntPtr.Zero);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        App.ShowSettings();
    }

    private void KillSwitchButton_Click(object sender, RoutedEventArgs e)
    {
        App.CleanupShell();
        Application.Current.Shutdown();
    }
}
