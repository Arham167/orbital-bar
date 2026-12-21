using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Taskbar.Services;

namespace Taskbar;

public partial class OsdFlyoutWindow : Window
{
    private readonly DispatcherTimer _hideTimer;

    public OsdFlyoutWindow()
    {
        InitializeComponent();
        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Services.ConfigService.Current.FlyoutAutoHideMs) };
        Services.ConfigService.ConfigChanged += cfg =>
        {
            _hideTimer.Interval = TimeSpan.FromMilliseconds(System.Math.Clamp(cfg.FlyoutAutoHideMs, 500, 10000));
        };
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            Hide();
        };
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
        Left = (SystemParameters.PrimaryScreenWidth - Width) / 2.0;
        Top = 18;

        var vol = VolumeService.Read();
        VolIcon.Text = vol.IsMuted ? "🔇" : "🔊";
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
        _hideTimer.Stop();
        _hideTimer.Start();
    }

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

