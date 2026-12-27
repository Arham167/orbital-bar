using System.Windows;
using System.Windows.Input;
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
            ("2. Bottom Pill & Quick Controls", "Hover the bottom edge of your screen to reveal the floating status pill. Click Wi-Fi, Bluetooth, Battery, or CPU for quick controls, or click the gear icon to toggle Settings."),
            ("3. Extras & Productivity Tools", "Click the Extras button in the bottom pill to open built-in utilities: Scratchpad (quick notes), Focus Timer (Pomodoro countdown), Color Picker (screen eyedropper), and Screen OCR (snip-to-text)."),
            ("4. Win Launcher", "Tap the Windows key (or Ctrl + Space) to open the Bento App Launcher with Pinned Apps, All Apps, Recent Files, and Power controls."),
            ("5. Flyouts & Media OSD", "Volume and media keys trigger a compact glass OSD HUD with playback controls, replacing the default Windows volume popup."),
            ("6. Settings & Kill Switch", "Customize hotkeys, hover delays, startup, and admin elevation in Settings. Need to exit fast? Use the red Kill Switch button in the bottom pill.")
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

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void CompleteOnboarding()
    {
        var cfg = ConfigService.Current;
        cfg.HasCompletedOnboarding = true;
        ConfigService.Save(cfg);
        Close();
    }
}

