using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Taskbar.Services;

namespace Taskbar;

public partial class OsdFlyoutWindow : Window
{
    private readonly DispatcherTimer _hideTimer;
    private readonly Native.NativeOsdSuppressor _osdSuppressor;
    private DateTime _lastOsdTimeUtc = DateTime.MinValue;

    public OsdFlyoutWindow()
    {
        InitializeComponent();
        _osdSuppressor = new Native.NativeOsdSuppressor();
        _osdSuppressor.OnNativeOsdSuppressed += OnNativeOsdSuppressed;
        Closed += (_, _) => _osdSuppressor.Dispose();
        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Services.ConfigService.Current.FlyoutAutoHideMs) };
        Services.ConfigService.ConfigChanged += cfg =>
        {
            _hideTimer.Interval = TimeSpan.FromMilliseconds(System.Math.Clamp(cfg.FlyoutAutoHideMs, 500, 10000));
        };
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            Close();
        };
    }

    public void ShowBrightnessOsd(int percent)
    {
        _lastOsdTimeUtc = DateTime.UtcNow;
        Left = (SystemParameters.PrimaryScreenWidth - Width) / 2.0;
        Top = 18;

        VolRow.Margin = new Thickness(0);
        MediaCard.Visibility = Visibility.Collapsed;
        VolIcon.Text = "☀";
        VolBar.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x4A, 0x90, 0xE2));
        VolBar.Value = Math.Clamp(percent, 0, 100);
        VolLabel.Text = $"{Math.Clamp(percent, 0, 100)}%";

        if (!IsVisible) Show();
        Native.NativeOsdSuppressor.HideNow();
        EnsureTopmostNoActivate();
        _hideTimer.Stop();
        _hideTimer.Start();
    }

    private void OnNativeOsdSuppressed()
    {
        var suppressedAt = DateTime.UtcNow;
        Dispatcher.BeginInvoke(async () =>
        {
            await System.Threading.Tasks.Task.Delay(60);
            if ((DateTime.UtcNow - _lastOsdTimeUtc).TotalMilliseconds < 120) return;

            var snap = await BrightnessService.ReadAsync();
            if (snap.IsSupported && (snap.Percent == 0 || snap.Percent == 100) &&
                (DateTime.UtcNow - _lastOsdTimeUtc).TotalMilliseconds >= 120)
            {
                ShowBrightnessOsd(snap.Percent);
            }
        });
    }

    public void ShowOsd()
    {
        var delay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        delay.Tick += (_, _) =>
        {
            delay.Stop();
            RefreshAndShow();
        };
        delay.Start();
    }

    private void RefreshAndShow()
    {
        _lastOsdTimeUtc = DateTime.UtcNow;
        Left = (SystemParameters.PrimaryScreenWidth - Width) / 2.0;
        Top = 18;

        VolRow.Margin = new Thickness(0, 0, 0, 14);
        MediaCard.Visibility = Visibility.Visible;
        var vol = VolumeService.Read();
        VolIcon.Text = vol.IsMuted ? "🔇" : "🔊";
        VolBar.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x4A, 0x90, 0xE2));
        VolBar.Value = vol.IsMuted ? 0 : vol.Percent;
        VolLabel.Text = vol.IsMuted ? "Mute" : $"{vol.Percent}";

        var media = MediaService.ReadActiveMedia();
        bool hasMedia = media.IsPlaying || !string.IsNullOrEmpty(media.Artist) || media.Thumbnail != null;
        MediaStatus.Text = media.IsPlaying ? "NOW PLAYING" : (hasMedia ? "PAUSED" : "MEDIA");
        MediaTitle.Text = hasMedia ? media.Title : "No Media";
        MediaArtist.Text = media.Artist;
        MediaArtist.Visibility = !string.IsNullOrEmpty(media.Artist) ? Visibility.Visible : Visibility.Collapsed;

        if (media.Thumbnail != null)
        {
            MediaThumb.Source = media.Thumbnail;
            MediaThumb.Visibility = Visibility.Visible;
            MediaIcon.Visibility = Visibility.Collapsed;
            MediaFallbackGlyph.Visibility = Visibility.Collapsed;
        }
        else
        {
            MediaThumb.Source = null;
            MediaThumb.Visibility = Visibility.Collapsed;
            MediaIcon.Source = hasMedia && !string.IsNullOrEmpty(media.ExePath)
                ? PinnedAppsService.GetIcon(media.ExePath)
                : null;
            bool hasIcon = MediaIcon.Source != null;
            MediaIcon.Visibility = hasIcon ? Visibility.Visible : Visibility.Collapsed;
            MediaFallbackGlyph.Visibility = hasIcon ? Visibility.Collapsed : Visibility.Visible;
        }

        if (!IsVisible) Show();
        Native.NativeOsdSuppressor.HideNow();
        EnsureTopmostNoActivate();
        _hideTimer.Stop();
        _hideTimer.Start();
    }

    private void EnsureTopmostNoActivate()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        int exStyle = GetWindowLong(hwnd, GwlExStyle);
        if ((exStyle & WsExNoActivate) == 0)
            SetWindowLong(hwnd, GwlExStyle, exStyle | WsExNoActivate);

        SetWindowPos(hwnd, HwndTopmost, 0, 0, 0, 0, SwpNomove | SwpNosize | SwpNoactivate | SwpShowwindow);
    }

    private const int GwlExStyle = -20;
    private const int WsExNoActivate = 0x08000000;
    private static readonly IntPtr HwndTopmost = new(-1);
    private const uint SwpNosize = 0x0001;
    private const uint SwpNomove = 0x0002;
    private const uint SwpNoactivate = 0x0010;
    private const uint SwpShowwindow = 0x0040;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    private void Prev_Click(object sender, MouseButtonEventArgs e)
    {
        MediaService.PrevTrack();
        ShowOsd();
    }

    private void PlayPause_Click(object sender, MouseButtonEventArgs e)
    {
        MediaService.TogglePlayPause();
        ShowOsd();
    }

    private void Next_Click(object sender, MouseButtonEventArgs e)
    {
        MediaService.NextTrack();
        ShowOsd();
    }
}

