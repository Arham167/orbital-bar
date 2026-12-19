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
        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.2) };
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
        MediaTitle.Text = media.IsPlaying ? media.Title : "No Media";
        MediaIcon.Source = media.IsPlaying && !string.IsNullOrEmpty(media.ExePath)
            ? PinnedAppsService.GetIcon(media.ExePath)
            : null;
        MediaIcon.Visibility = MediaIcon.Source != null ? Visibility.Visible : Visibility.Collapsed;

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

