using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace Taskbar;

public partial class FocusTimerWindow : Window
{
    private readonly DispatcherTimer _timer;
    private int _remainingSeconds;
    private bool _isPaused;

    public bool IsRunning => IsVisible && _remainingSeconds > 0;

    public FocusTimerWindow()
    {
        InitializeComponent();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Tick();

        Left = SystemParameters.PrimaryScreenWidth - 220;
        Top = 24;
    }

    public void Start(int seconds)
    {
        _remainingSeconds = seconds;
        _isPaused = false;
        PauseIcon.Text = "⏸";
        UpdateText();
        _timer.Start();
        if (!IsVisible) Show();
    }

    public void StopAndHide()
    {
        _timer.Stop();
        _remainingSeconds = 0;
        Close();
    }

    private void Tick()
    {
        if (_isPaused) return;
        if (_remainingSeconds <= 1)
        {
            StopAndHide();
            System.Media.SystemSounds.Asterisk.Play();
            return;
        }
        _remainingSeconds--;
        UpdateText();
    }

    private void UpdateText()
    {
        var ts = TimeSpan.FromSeconds(_remainingSeconds);
        TimerText.Text = $"⏱ {(int)ts.TotalMinutes:D2}:{ts.Seconds:D2}";
    }

    private void Border_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (PauseBtn.IsMouseOver || CloseBtn.IsMouseOver) return;
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void PauseBtn_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _isPaused = !_isPaused;
        PauseIcon.Text = _isPaused ? "▶" : "⏸";
    }

    private void CloseBtn_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        StopAndHide();
    }
}

