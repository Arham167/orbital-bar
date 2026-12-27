using System.Windows;
using System.Windows.Input;
using Taskbar.Services;

namespace Taskbar;

public partial class SettingsWindow : Window
{
    private bool _listeningForKey;
    private bool _initializing = true;

    public SettingsWindow()
    {
        InitializeComponent();
        var cfg = ConfigService.Current;
        TriggerKeyText.Text = cfg.WheelTriggerLabel;
        HoldDelaySlider.Value = cfg.WheelHoldDelayMs;
        DelayValueText.Text = $"{cfg.WheelHoldDelayMs} ms";
        PillDelaySlider.Value = cfg.PillRevealDelayMs;
        PillDelayValueText.Text = $"{cfg.PillRevealDelayMs} ms";
        PillHideDelaySlider.Value = cfg.PillHideDelayMs;
        PillHideDelayValueText.Text = $"{cfg.PillHideDelayMs} ms";
        FlyoutDelaySlider.Value = cfg.FlyoutAutoHideMs;
        FlyoutDelayValueText.Text = $"{cfg.FlyoutAutoHideMs} ms";
        StartupCheckBox.IsChecked = cfg.StartWithWindows;
        RunAsAdminCheckBox.IsChecked = cfg.RunAsAdmin;
        _initializing = false;

        PreviewKeyDown += OnPreviewKeyDown;
    }

    private void PickKeyButton_Click(object sender, RoutedEventArgs e)
    {
        _listeningForKey = true;
        PickKeyButton.Content = "Press any key...";
        TriggerKeyText.Text = "Listening...";
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_listeningForKey) return;
        e.Handled = true;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape)
        {
            _listeningForKey = false;
            PickKeyButton.Content = "Change Key";
            TriggerKeyText.Text = ConfigService.Current.WheelTriggerLabel;
            return;
        }

        int vk = KeyInterop.VirtualKeyFromKey(key);
        string label = key == Key.Oem3 ? "` / ~" : key.ToString();

        var cfg = ConfigService.Current;
        cfg.WheelTriggerVk = vk;
        cfg.WheelTriggerLabel = label;
        ConfigService.Save(cfg);

        _listeningForKey = false;
        PickKeyButton.Content = "Change Key";
        TriggerKeyText.Text = label;
    }

    private void HoldDelaySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_initializing) return;
        int ms = (int)e.NewValue;
        DelayValueText.Text = $"{ms} ms";
        var cfg = ConfigService.Current;
        cfg.WheelHoldDelayMs = ms;
        ConfigService.Save(cfg);
    }

    private void PillDelaySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_initializing) return;
        int ms = (int)e.NewValue;
        PillDelayValueText.Text = $"{ms} ms";
        var cfg = ConfigService.Current;
        cfg.PillRevealDelayMs = ms;
        ConfigService.Save(cfg);
    }

    private void PillHideDelaySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_initializing) return;
        int ms = (int)e.NewValue;
        PillHideDelayValueText.Text = $"{ms} ms";
        var cfg = ConfigService.Current;
        cfg.PillHideDelayMs = ms;
        ConfigService.Save(cfg);
    }

    private void FlyoutDelaySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_initializing) return;
        int ms = (int)e.NewValue;
        FlyoutDelayValueText.Text = $"{ms} ms";
        var cfg = ConfigService.Current;
        cfg.FlyoutAutoHideMs = ms;
        ConfigService.Save(cfg);
    }

    private void StartupCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        bool enabled = StartupCheckBox.IsChecked == true;
        var cfg = ConfigService.Current;
        cfg.StartWithWindows = enabled;
        ConfigService.Save(cfg);
        App.SetStartup(enabled);
    }

    private void RunAsAdminCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        bool enabled = RunAsAdminCheckBox.IsChecked == true;
        var cfg = ConfigService.Current;
        cfg.RunAsAdmin = enabled;
        ConfigService.Save(cfg);
        if (cfg.StartWithWindows)
            App.SetStartup(true);

        if (enabled && !App.IsRunningAsAdmin())
        {
            App.RelaunchAsAdmin();
        }
    }

    private void ReplayOnboarding_Click(object sender, RoutedEventArgs e)
    {
        Close();
        App.ShowOnboarding();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}

