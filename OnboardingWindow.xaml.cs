using System.Windows;
using Taskbar.Services;

namespace Taskbar;

public partial class OnboardingWindow : Window
{
    private int _step;

    private readonly (string Title, string Body)[] _steps;

    public OnboardingWindow()
    {
        InitializeComponent();
        string trigger = ConfigService.Current.WheelTriggerLabel;
        _steps =
        [
            ("1. App Wheel", $"Hold {trigger} to open the radial App Wheel. Release on a slice to switch or launch. Right-click any slice to pin/unpin, or drag pinned slices to reorder."),
            ("2. Bottom Pill", "Hover the bottom edge of your screen to reveal the floating status pill. Click Wi-Fi, Bluetooth, Battery, or CPU for quick controls, or use the gear icon for Settings."),
            ("3. Win Launcher", "Tap the Windows key (or Ctrl + Space) to open the Bento App Launcher with Pinned Apps, All Apps, Recent Files, and Power controls."),
            ("4. Flyouts & OSD", "Volume and media keys trigger a compact glass OSD HUD with playback controls, replacing the default Windows volume popup.")
        ];
        RenderStep();
    }

    private void RenderStep()
    {
        StepCounterText.Text = $"Step {_step + 1} of {_steps.Length}";
        StepTitleText.Text = _steps[_step].Title;
        StepBodyText.Text = _steps[_step].Body;
        BackButton.Visibility = _step > 0 ? Visibility.Visible : Visibility.Collapsed;
        NextButton.Content = _step == _steps.Length - 1 ? "Get Started" : "Next";
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        if (_step > 0)
        {
            _step--;
            RenderStep();
        }
    }

    private void NextButton_Click(object sender, RoutedEventArgs e)
    {
        if (_step < _steps.Length - 1)
        {
            _step++;
            RenderStep();
        }
        else
        {
            CompleteOnboarding();
        }
    }

    private void SkipButton_Click(object sender, RoutedEventArgs e)
    {
        CompleteOnboarding();
    }

    private void CompleteOnboarding()
    {
        var cfg = ConfigService.Current;
        cfg.HasCompletedOnboarding = true;
        ConfigService.Save(cfg);
        Close();
    }
}

