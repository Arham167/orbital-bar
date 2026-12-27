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
    private readonly DispatcherTimer _waveTimer;
    private readonly DispatcherTimer _mediaHoverTimer;
    private readonly DispatcherTimer _mediaCloseTimer;
    private FocusTimerWindow? _focusTimerWindow;
    private ScratchpadWindow? _scratchpadWindow;
    private bool _keepAwakeEnabled;
    private readonly SystemStatsService _statsService = new();
    private DateTime _lastHoverTime = DateTime.MinValue;
    private DateTime _lastNetCheck = DateTime.MinValue;
    private bool _isShown;
    private bool _isMediaPlaying;
    private double _dpiScaleX = 1.0;
    private double _dpiScaleY = 1.0;
    private int _screenHeightPx;
    private DateTime? _edgeEnterTime;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        SizeChanged += (_, _) => UpdatePosition();
        ExtrasPopup.Closed += (_, _) =>
        {
            if (ExtrasButton.IsMouseOver)
            {
                _suppressNextExtrasOpen = true;
            }
        };
        ExtrasButton.MouseLeave += (_, _) => _suppressNextExtrasOpen = false;

        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += (_, _) => UpdateClock();
        _clockTimer.Start();
        ConfigService.ConfigChanged += _ => Dispatcher.Invoke(UpdateClock);
        UpdateClock();

        _statsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _statsTimer.Tick += (_, _) => UpdateStats();
        _statsTimer.Start();

        _hoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        _hoverTimer.Tick += (_, _) => CheckHover();
        _hoverTimer.Start();

        _waveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(85) };
        _waveTimer.Tick += (_, _) => UpdateWaveform();

        _mediaHoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _mediaHoverTimer.Tick += (_, _) =>
        {
            _mediaHoverTimer.Stop();
            _ = UpdateMediaCardAsync();
            MediaPopup.IsOpen = true;
        };

        _mediaCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _mediaCloseTimer.Tick += (_, _) =>
        {
            _mediaCloseTimer.Stop();
            MediaPopup.IsOpen = false;
        };

        UpdateStats();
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

        _screenHeightPx = (int)Math.Ceiling(screenHeight * _dpiScaleY);

        App.AppBarManager.SetFullScreenWorkArea();

        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        // Re-assert work area & hidden taskbar after login in case explorer.exe initializes late
        var reassertTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        int reassertCount = 0;
        reassertTimer.Tick += (_, _) =>
        {
            App.TaskbarManager.EnforceHidden();
            App.AppBarManager.ReassertFullScreenWorkArea();
            if (++reassertCount >= 3) reassertTimer.Stop();
        };
        reassertTimer.Start();

        Hide();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            MaxWidth = Math.Max(480, SystemParameters.WorkArea.Width - 24);
            _screenHeightPx = (int)Math.Ceiling(SystemParameters.PrimaryScreenHeight * _dpiScaleY);
            UpdatePosition();
            App.TaskbarManager.EnforceHidden();
            App.AppBarManager.ReassertFullScreenWorkArea();
        });
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        var source = System.Windows.Interop.HwndSource.FromHwnd(hwnd);
        source?.AddHook(WndProc);
        // Ctrl + Alt + Shift + R: emergency taskbar restore & exit
        RegisterHotKey(hwnd, 9001, 0x0001 | 0x0002 | 0x0004, 0x52);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WmHotkey = 0x0312;
        if (msg == WmHotkey && wParam.ToInt32() == 9001)
        {
            handled = true;
            App.CleanupShell();
            Application.Current.Shutdown();
        }
        return IntPtr.Zero;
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

        bool mouseDown = (GetAsyncKeyState(0x01 /* VK_LBUTTON */) & 0x8000) != 0
                      || (GetAsyncKeyState(0x02 /* VK_RBUTTON */) & 0x8000) != 0;

        if (!_isShown && (mouseDown || IsSnippingOverlayActive()))
        {
            _edgeEnterTime = null;
            return;
        }

        bool atBottomEdge = pt.Y >= _screenHeightPx - 4;
        bool insidePill = IsVisible &&
            pt.X >= Left * _dpiScaleX && pt.X <= (Left + Width) * _dpiScaleX &&
            pt.Y >= Top * _dpiScaleY && pt.Y <= (Top + Height) * _dpiScaleY;

        if (atBottomEdge || insidePill || StatsPopup.IsOpen || MediaPopup.IsOpen || ExtrasPopup.IsOpen)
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

        var opacityEase = new CubicEase { EasingMode = EasingMode.EaseOut };
        var springEase = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.22 };
        var dur = TimeSpan.FromMilliseconds(240);

        PillBorder.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = opacityEase });
        PillTranslate.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, new DoubleAnimation(0, dur) { EasingFunction = springEase });
        if (_isMediaPlaying && !_waveTimer.IsEnabled) _waveTimer.Start();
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

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    private static bool IsSnippingOverlayActive()
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        GetWindowThreadProcessId(fg, out uint pid);
        if (pid == 0) return false;
        try
        {
            using var proc = System.Diagnostics.Process.GetProcessById((int)pid);
            return proc.ProcessName.Equals("ScreenClippingHost", StringComparison.OrdinalIgnoreCase)
                || proc.ProcessName.Equals("SnippingTool", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private void UpdateClock()
    {
        string timeFmt = ConfigService.Current.Use24HourTime ? "HH:mm" : "h:mm tt";
        ClockText.Text = DateTime.Now.ToString($"ddd, MMM d  •  {timeFmt}");
    }

    private void UpdateStats()
    {
        var s = _statsService.Read();
        CompactStatsText.Text = $"CPU {s.CpuPercent}% · GPU {s.GpuPercent}%";
        PopupCpuText.Text = $"CPU: {s.CpuPercent}%  •  GPU: {s.GpuPercent}%";
        PopupRamText.Text = $"RAM: {s.RamUsedGb:F1} / {s.RamTotalGb:F0} GB ({s.RamPercent}%)";
        PopupDiskText.Text = $"Disk: {s.DiskFreeGb:F0} / {s.DiskTotalGb:F0} GB free";

        var privacy = PrivacyIndicatorService.ReadActive();
        PrivacyPill.Visibility = privacy.AnyActive ? Visibility.Visible : Visibility.Collapsed;
        CamBadge.Visibility = privacy.CameraApps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        MicBadge.Visibility = privacy.MicrophoneApps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        LocBadge.Visibility = privacy.LocationApps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (privacy.AnyActive)
        {
            var parts = new System.Collections.Generic.List<string>();
            if (privacy.CameraApps.Count > 0) parts.Add($"Camera: {string.Join(", ", privacy.CameraApps)}");
            if (privacy.MicrophoneApps.Count > 0) parts.Add($"Mic: {string.Join(", ", privacy.MicrophoneApps)}");
            if (privacy.LocationApps.Count > 0) parts.Add($"Location: {string.Join(", ", privacy.LocationApps)}");
            PrivacyPill.ToolTip = string.Join("\n", parts);
        }

        var vol = VolumeService.Read();
        VolumeText.Text = vol.IsMuted ? "Muted" : $"Vol {vol.Percent}%";

        var bat = BatteryService.Read();
        if (bat.HasBattery)
        {
            BatteryIconGrid.Visibility = Visibility.Visible;
            var pct = Math.Clamp(bat.Percent, 0, 100);
            BatteryFill.Width = pct / 100.0 * 13.6;
            BatteryFill.Background = bat.IsCharging
                ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x4A, 0xDE, 0x80))
                : pct <= 20
                    ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF8, 0x71, 0x71))
                    : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF));
            BatteryText.Text = bat.IsCharging ? $"⚡ {pct}%" : $"{pct}%";
        }
        else
        {
            BatteryIconGrid.Visibility = Visibility.Collapsed;
            BatteryText.Text = "AC";
        }

        if ((DateTime.UtcNow - _lastNetCheck).TotalSeconds >= 15)
        {
            _lastNetCheck = DateTime.UtcNow;
            _ = System.Threading.Tasks.Task.Run(() => MediaService.GetWifiStatusText())
                .ContinueWith(t =>
                {
                    if (t.IsCompletedSuccessfully)
                    {
                        var ssid = t.Result;
                        Dispatcher.BeginInvoke(() =>
                            WifiText.Text = ssid == "No Net" ? "✕ No Net" : $"📶 {ssid}");
                    }
                });
            _ = UpdateBluetoothAsync();
        }

        var media = MediaService.ReadActiveMedia();
        _isMediaPlaying = media.IsPlaying;
        MediaText.Text = media.IsPlaying ? $"⏯ {media.Title}" : "▶ Media";
        MediaFlyoutTitle.Text = media.IsPlaying ? media.Title : "No Media Playing";
        WaveformPanel.Visibility = media.IsPlaying ? Visibility.Visible : Visibility.Collapsed;
        if (media.IsPlaying && _isShown && !_waveTimer.IsEnabled) _waveTimer.Start();
        else if ((!media.IsPlaying || !_isShown) && _waveTimer.IsEnabled) _waveTimer.Stop();
    }

    private void UpdateWaveform()
    {
        if (!_isShown || !_isMediaPlaying)
        {
            _waveTimer.Stop();
            return;
        }
        float peak = MediaService.GetAudioPeakLevel();
        double baseH = 3.0 + peak * 11.0;
        var rnd = Random.Shared;
        WaveBar1.Height = Math.Clamp(baseH * (0.6 + rnd.NextDouble() * 0.5), 3, 14);
        WaveBar2.Height = Math.Clamp(baseH * (0.8 + rnd.NextDouble() * 0.5), 3, 14);
        WaveBar3.Height = Math.Clamp(baseH * (0.5 + rnd.NextDouble() * 0.6), 3, 14);
        WaveBar4.Height = Math.Clamp(baseH * (0.7 + rnd.NextDouble() * 0.5), 3, 14);
    }

    private async System.Threading.Tasks.Task UpdateMediaCardAsync()
    {
        var smtc = await MediaService.TryGetSmtcInfoAsync();
        if (smtc.HasValue)
        {
            var info = smtc.Value;
            MediaFlyoutTitle.Text = info.Title;
            if (!string.IsNullOrWhiteSpace(info.Artist))
            {
                MediaFlyoutArtist.Text = info.Artist;
                MediaFlyoutArtist.Visibility = Visibility.Visible;
            }
            else
            {
                MediaFlyoutArtist.Visibility = Visibility.Collapsed;
            }

            if (info.Thumbnail != null)
            {
                MediaFlyoutArt.Source = info.Thumbnail;
                MediaFlyoutArtBorder.Visibility = Visibility.Visible;
            }
            else
            {
                MediaFlyoutArtBorder.Visibility = Visibility.Collapsed;
            }
        }
    }

    private async System.Threading.Tasks.Task UpdateBluetoothAsync()
    {
        var bt = await BluetoothService.GetStatusAsync();
        BtText.Text = bt.IsOn ? $"🔵 {bt.Label}" : $"○ {bt.Label}";
    }

    private CalendarFlyoutWindow? _calendarFlyout;
    private DateTime _lastCalendarClosedUtc = DateTime.MinValue;

    private CalendarFlyoutWindow GetCalendarFlyout()
    {
        if (_calendarFlyout == null)
        {
            _calendarFlyout = new CalendarFlyoutWindow();
            _calendarFlyout.Closed += (_, _) =>
            {
                _lastCalendarClosedUtc = DateTime.UtcNow;
                _calendarFlyout = null;
            };
        }
        return _calendarFlyout;
    }

    private void ClockText_Click(object sender, MouseButtonEventArgs e)
    {
        if (_calendarFlyout == null && (DateTime.UtcNow - _lastCalendarClosedUtc).TotalMilliseconds < 300)
            return;
        GetCalendarFlyout().Toggle(this);
    }

    private SystemFlyoutWindow? _systemFlyout;
    private DateTime _lastSystemFlyoutClosedUtc = DateTime.MinValue;

    private SystemFlyoutWindow GetSystemFlyout()
    {
        if (_systemFlyout == null)
        {
            _systemFlyout = new SystemFlyoutWindow();
            _systemFlyout.Closed += (_, _) =>
            {
                _lastSystemFlyoutClosedUtc = DateTime.UtcNow;
                _systemFlyout = null;
            };
        }
        return _systemFlyout;
    }

    private void WifiText_Click(object sender, MouseButtonEventArgs e)
    {
        if (_systemFlyout == null && (DateTime.UtcNow - _lastSystemFlyoutClosedUtc).TotalMilliseconds < 300)
            return;
        GetSystemFlyout().ToggleTab(SystemFlyoutTab.Wifi, this);
    }

    private void BatteryText_Click(object sender, MouseButtonEventArgs e)
    {
        if (_systemFlyout == null && (DateTime.UtcNow - _lastSystemFlyoutClosedUtc).TotalMilliseconds < 300)
            return;
        GetSystemFlyout().ToggleTab(SystemFlyoutTab.Battery, this);
    }

    private void BtText_Click(object sender, MouseButtonEventArgs e)
    {
        if (_systemFlyout == null && (DateTime.UtcNow - _lastSystemFlyoutClosedUtc).TotalMilliseconds < 300)
            return;
        GetSystemFlyout().ToggleTab(SystemFlyoutTab.Bluetooth, this);
    }

    private void MediaPill_Click(object sender, MouseButtonEventArgs e)
    {
        MediaService.TogglePlayPause();
    }

    private void MediaPill_RightClick(object sender, MouseButtonEventArgs e)
    {
        _ = UpdateMediaCardAsync();
        MediaPopup.IsOpen = !MediaPopup.IsOpen;
    }

    private void MediaPill_MouseEnter(object sender, MouseEventArgs e)
    {
        _mediaCloseTimer.Stop();
        if (!MediaPopup.IsOpen) _mediaHoverTimer.Start();
    }

    private void MediaPill_MouseLeave(object sender, MouseEventArgs e)
    {
        _mediaHoverTimer.Stop();
        if (!MediaPopup.IsMouseOver) _mediaCloseTimer.Start();
    }

    private void MediaPopup_MouseEnter(object sender, MouseEventArgs e)
    {
        _mediaCloseTimer.Stop();
    }

    private void MediaPopup_MouseLeave(object sender, MouseEventArgs e)
    {
        if (!MediaPill.IsMouseOver) _mediaCloseTimer.Start();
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

    private void VolumePill_MouseEnter(object sender, MouseEventArgs e)
    {
        VolumeDownBtn.Visibility = Visibility.Visible;
        VolumeUpBtn.Visibility = Visibility.Visible;
    }

    private void VolumePill_MouseLeave(object sender, MouseEventArgs e)
    {
        VolumeDownBtn.Visibility = Visibility.Collapsed;
        VolumeUpBtn.Visibility = Visibility.Collapsed;
    }

    private void VolumePill_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        VolumeService.AdjustVolume(e.Delta > 0 ? 0.02f : -0.02f);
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

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        App.ToggleSettings();
    }

    private void KillSwitchButton_Click(object sender, RoutedEventArgs e)
    {
        App.CleanupShell();
        Application.Current.Shutdown();
    }

    // --- Extras / Quick Actions ---
    private bool _suppressNextExtrasOpen;

    private void ExtrasButton_Click(object sender, RoutedEventArgs e)
    {
        if (_suppressNextExtrasOpen)
        {
            _suppressNextExtrasOpen = false;
            return;
        }

        ExtrasStopTimerBtn.Visibility = (_focusTimerWindow?.IsRunning == true) ? Visibility.Visible : Visibility.Collapsed;
        ExtrasPopup.IsOpen = !ExtrasPopup.IsOpen;
    }

    private async void ExtrasAutoScreenshot_Click(object sender, MouseButtonEventArgs e)
    {
        ExtrasPopup.IsOpen = false;
        await CaptureFullScreenAsync();
    }

    private void ExtrasManualScreenshot_Click(object sender, MouseButtonEventArgs e)
    {
        ExtrasPopup.IsOpen = false;
        LaunchManualCapture();
    }

    private void ExtrasFocus25_Click(object sender, MouseButtonEventArgs e)
    {
        ExtrasPopup.IsOpen = false;
        StartFocusTimer(25 * 60);
    }

    private void ExtrasFocus15_Click(object sender, MouseButtonEventArgs e)
    {
        ExtrasPopup.IsOpen = false;
        StartFocusTimer(15 * 60);
    }

    private void ExtrasBreak5_Click(object sender, MouseButtonEventArgs e)
    {
        ExtrasPopup.IsOpen = false;
        StartFocusTimer(5 * 60);
    }

    private void ExtrasStopTimer_Click(object sender, MouseButtonEventArgs e)
    {
        ExtrasPopup.IsOpen = false;
        StopFocusTimer();
    }

    private void StartFocusTimer(int seconds)
    {
        if (_focusTimerWindow == null)
        {
            _focusTimerWindow = new FocusTimerWindow();
            _focusTimerWindow.Closed += (_, _) => _focusTimerWindow = null;
        }
        _focusTimerWindow.Start(seconds);
    }

    private void StopFocusTimer()
    {
        _focusTimerWindow?.StopAndHide();
    }

    private void ExtrasOcr_Click(object sender, MouseButtonEventArgs e)
    {
        ExtrasPopup.IsOpen = false;
        new ScreenOcrWindow().Show();
    }

    private void ExtrasColorPicker_Click(object sender, MouseButtonEventArgs e)
    {
        ExtrasPopup.IsOpen = false;
        new ColorPickerWindow().Show();
    }

    private void ExtrasScratchpad_Click(object sender, MouseButtonEventArgs e)
    {
        ExtrasPopup.IsOpen = false;
        if (_scratchpadWindow == null)
        {
            _scratchpadWindow = new ScratchpadWindow();
            _scratchpadWindow.Closed += (_, _) => _scratchpadWindow = null;
        }
        if (_scratchpadWindow.IsVisible)
        {
            _scratchpadWindow.Activate();
        }
        else
        {
            _scratchpadWindow.Show();
            _scratchpadWindow.Activate();
        }
    }

    private void ExtrasKeepAwake_Click(object sender, MouseButtonEventArgs e)
    {
        _keepAwakeEnabled = !_keepAwakeEnabled;
        if (_keepAwakeEnabled)
        {
            SetThreadExecutionState(ES_CONTINUOUS | ES_DISPLAY_REQUIRED | ES_SYSTEM_REQUIRED);
            ExtrasKeepAwakeText.Text = "☕  Keep Awake: ON";
            ExtrasKeepAwakeBtn.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x38, 0x38, 0xBD, 0xF8));
        }
        else
        {
            SetThreadExecutionState(ES_CONTINUOUS);
            ExtrasKeepAwakeText.Text = "☕  Keep Awake: OFF";
            ExtrasKeepAwakeBtn.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint esFlags);
    private const uint ES_CONTINUOUS = 0x80000000;
    private const uint ES_SYSTEM_REQUIRED = 0x00000001;
    private const uint ES_DISPLAY_REQUIRED = 0x00000002;

    // --- Screenshot (Auto Full-Screen & Manual Capture) ---

    private async System.Threading.Tasks.Task CaptureFullScreenAsync()
    {
        try
        {
            Hide();
            await System.Threading.Tasks.Task.Delay(140);

            int left = GetSystemMetrics(76 /* SM_XVIRTUALSCREEN */);
            int top = GetSystemMetrics(77 /* SM_YVIRTUALSCREEN */);
            int width = GetSystemMetrics(78 /* SM_CXVIRTUALSCREEN */);
            int height = GetSystemMetrics(79 /* SM_CYVIRTUALSCREEN */);

            IntPtr hdcScreen = GetDC(IntPtr.Zero);
            IntPtr hdcMem = CreateCompatibleDC(hdcScreen);
            IntPtr hBitmap = CreateCompatibleBitmap(hdcScreen, width, height);
            IntPtr hOld = SelectObject(hdcMem, hBitmap);
            BitBlt(hdcMem, 0, 0, width, height, hdcScreen, left, top, 0x00CC0020 /* SRCCOPY */);
            SelectObject(hdcMem, hOld);
            DeleteDC(hdcMem);
            ReleaseDC(IntPtr.Zero, hdcScreen);

            try
            {
                var bmpSource = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                    hBitmap, IntPtr.Zero, Int32Rect.Empty,
                    System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
                bmpSource.Freeze();
                Clipboard.SetImage(bmpSource);

                string dir = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                    "Screenshots");
                System.IO.Directory.CreateDirectory(dir);
                string filePath = System.IO.Path.Combine(dir, $"Screenshot_{DateTime.Now:yyyyMMdd_HHmmss}.png");

                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmpSource));
                using var fs = new System.IO.FileStream(filePath, System.IO.FileMode.Create);
                encoder.Save(fs);
            }
            finally
            {
                DeleteObject(hBitmap);
            }
        }
        catch { }
        finally
        {
            if (_isShown) Show();
        }
    }

    private void LaunchManualCapture()
    {
        Hide();
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-screenclip:")
            {
                UseShellExecute = true
            });
        }
        catch { }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int nWidth, int nHeight);

    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool BitBlt(IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest, IntPtr hdcSrc, int xSrc, int ySrc, int rop);

    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr hdc);

    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);
}
