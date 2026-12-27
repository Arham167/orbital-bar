using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Taskbar.Services;

namespace Taskbar;

public partial class CalendarFlyoutWindow : Window
{
    private readonly DispatcherTimer _timer;
    private DateTime _displayMonth;
    private DateTime? _selectedDate;
    private DateTime _lastDeactivatedUtc = DateTime.MinValue;
    private Window? _ownerPill;
    private bool _isClosing;
    private bool _isDropdownOpen;

    private static readonly (string Id, string Label)[] AvailableTimeZones =
        TimeZoneInfo.GetSystemTimeZones()
            .OrderBy(tz => tz.BaseUtcOffset)
            .Select(tz => (tz.Id, tz.DisplayName))
            .ToArray();

    public CalendarFlyoutWindow()
    {
        InitializeComponent();
        _displayMonth = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1);

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => UpdateLiveClocks();

        Closing += (_, _) =>
        {
            _isClosing = true;
            _timer.Stop();
        };
    }

    private void SafeClose()
    {
        if (_isClosing) return;
        _isClosing = true;
        _timer.Stop();
        Close();
    }

    public void Toggle(Window ownerPill)
    {
        if (IsVisible || (DateTime.UtcNow - _lastDeactivatedUtc).TotalMilliseconds < 250)
        {
            SafeClose();
            return;
        }

        _ownerPill = ownerPill;
        _displayMonth = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1);
        _selectedDate = null;
        _isDropdownOpen = false;
        TimezoneDropdownPanel.Visibility = Visibility.Collapsed;
        TimezoneDropdownLabel.Text = "Pick Timezones ▾";
        TimeFormatLabel.Text = ConfigService.Current.Use24HourTime ? "24h" : "12h";

        UpdateLiveClocks();
        RenderCalendar();
        RenderWorldClocks();

        if (!IsVisible) Show();
        UpdateLayout();
        PositionAbovePill(ownerPill);
        Activate();
        _timer.Start();
    }

    private void PositionAbovePill(Window ownerPill)
    {
        UpdateLayout();
        double screenW = SystemParameters.PrimaryScreenWidth;
        double screenH = SystemParameters.PrimaryScreenHeight;

        double left = (screenW - Width) / 2;
        double top = Math.Max(12, screenH - ActualHeight - 70);

        if (ownerPill != null && ownerPill.IsVisible)
        {
            left = ownerPill.Left + (ownerPill.Width - Width) / 2;
            top = Math.Max(12, ownerPill.Top - ActualHeight - 8);
        }

        Left = Math.Max(12, Math.Min(left, screenW - Width - 12));
        Top = top;
    }

    private void UpdateLiveClocks()
    {
        var now = DateTime.Now;
        bool use24 = ConfigService.Current.Use24HourTime;
        LiveTimeText.Text = now.ToString(use24 ? "HH:mm:ss" : "h:mm:ss tt");
        LiveDateText.Text = now.ToString("dddd, MMM d, yyyy");
        UpdateWorldClockTimes();
    }

    private void RenderCalendar()
    {
        var today = DateTime.Today;
        MonthYearText.Text = _displayMonth.ToString("MMMM yyyy");
        TodayBtn.Visibility = (_displayMonth.Year != today.Year || _displayMonth.Month != today.Month)
            ? Visibility.Visible
            : Visibility.Collapsed;

        CalendarGrid.Children.Clear();

        int firstDayOfWeek = (int)_displayMonth.DayOfWeek; // 0 = Sunday
        var gridStart = _displayMonth.AddDays(-firstDayOfWeek);

        for (int i = 0; i < 42; i++)
        {
            var date = gridStart.AddDays(i);
            bool isCurrentMonth = date.Month == _displayMonth.Month;
            bool isToday = date == today;
            bool isSelected = _selectedDate.HasValue && date == _selectedDate.Value;

            var cell = new Border
            {
                CornerRadius = new CornerRadius(8),
                Margin = new Thickness(2),
                Padding = new Thickness(0, 6, 0, 6),
                Cursor = Cursors.Hand,
                Background = isToday
                    ? new SolidColorBrush(Color.FromRgb(0x4A, 0x90, 0xE2))
                    : isSelected
                        ? new SolidColorBrush(Color.FromArgb(0x33, 0x4A, 0x90, 0xE2))
                        : Brushes.Transparent,
                BorderThickness = isSelected && !isToday ? new Thickness(1) : new Thickness(0),
                BorderBrush = isSelected && !isToday
                    ? new SolidColorBrush(Color.FromRgb(0x4A, 0x90, 0xE2))
                    : Brushes.Transparent
            };

            var text = new TextBlock
            {
                Text = date.Day.ToString(),
                FontSize = 12,
                FontWeight = isToday ? FontWeights.Bold : FontWeights.Normal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = isToday
                    ? Brushes.White
                    : isCurrentMonth
                        ? new SolidColorBrush(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF))
                        : new SolidColorBrush(Color.FromArgb(0x44, 0xFF, 0xFF, 0xFF))
            };

            cell.Child = text;
            var capturedDate = date;
            cell.MouseLeftButtonUp += (_, _) =>
            {
                _selectedDate = capturedDate;
                if (capturedDate.Month != _displayMonth.Month || capturedDate.Year != _displayMonth.Year)
                {
                    _displayMonth = new DateTime(capturedDate.Year, capturedDate.Month, 1);
                }
                RenderCalendar();
                UpdateDateDiff(capturedDate);
            };

            CalendarGrid.Children.Add(cell);
        }

        if (_selectedDate.HasValue)
        {
            UpdateDateDiff(_selectedDate.Value);
        }
        else
        {
            DateDiffText.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateDateDiff(DateTime selected)
    {
        int diff = (selected.Date - DateTime.Today).Days;
        DateDiffText.Text = diff switch
        {
            0 => "Today",
            1 => "Tomorrow",
            -1 => "Yesterday",
            > 1 => $"{selected:MMM d, yyyy}  •  in {diff} days",
            < -1 => $"{selected:MMM d, yyyy}  •  {-diff} days ago"
        };
        DateDiffText.Visibility = Visibility.Visible;
    }

    private List<string> GetPinnedIds()
    {
        var list = ConfigService.Current.PinnedTimeZones;
        if (list == null)
        {
            list = new List<string> { "UTC" };
            ConfigService.Current.PinnedTimeZones = list;
        }
        return list;
    }

    private void TogglePinTimeZone(string tzId)
    {
        var cfg = ConfigService.Current;
        cfg.PinnedTimeZones ??= new List<string>();
        if (cfg.PinnedTimeZones.Contains(tzId))
            cfg.PinnedTimeZones.Remove(tzId);
        else
            cfg.PinnedTimeZones.Add(tzId);

        ConfigService.Save(cfg);
        RenderWorldClocks();
    }

    private void RenderWorldClocks()
    {
        var pinned = GetPinnedIds();
        PinnedClocksPanel.Children.Clear();

        if (pinned.Count == 0)
        {
            PinnedClocksPanel.Children.Add(new TextBlock
            {
                Text = "No pinned timezones. Pick one from the dropdown.",
                Foreground = new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)),
                FontSize = 11,
                Margin = new Thickness(2, 2, 2, 4)
            });
        }
        else
        {
            foreach (var tzId in pinned)
            {
                var label = AvailableTimeZones.FirstOrDefault(t => t.Id == tzId).Label ?? tzId;
                var row = new Border
                {
                    Style = (Style)FindResource("ListRowBtn"),
                    Tag = tzId
                };

                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var nameText = new TextBlock
                {
                    Text = label,
                    Foreground = new SolidColorBrush(Color.FromArgb(0xEE, 0xFF, 0xFF, 0xFF)),
                    FontSize = 12,
                    FontWeight = FontWeights.Medium,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(nameText, 0);

                var timeText = new TextBlock
                {
                    Tag = "TimeText",
                    Foreground = new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)),
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 10, 0)
                };
                Grid.SetColumn(timeText, 1);

                var unpinBtn = new TextBlock
                {
                    Text = "✕",
                    Foreground = new SolidColorBrush(Color.FromArgb(0x77, 0xFF, 0xFF, 0xFF)),
                    FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center,
                    Cursor = Cursors.Hand,
                    ToolTip = "Unpin"
                };
                var capturedId = tzId;
                unpinBtn.MouseLeftButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    TogglePinTimeZone(capturedId);
                };
                Grid.SetColumn(unpinBtn, 2);

                grid.Children.Add(nameText);
                grid.Children.Add(timeText);
                grid.Children.Add(unpinBtn);
                row.Child = grid;
                PinnedClocksPanel.Children.Add(row);
            }
        }

        // Populate dropdown list
        TimezoneDropdownList.Children.Clear();
        foreach (var (id, label) in AvailableTimeZones)
        {
            bool isPinned = pinned.Contains(id);
            var row = new Border
            {
                Style = (Style)FindResource("ListRowBtn"),
                Tag = id
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameText = new TextBlock
            {
                Text = label,
                Foreground = new SolidColorBrush(Color.FromArgb(0xEE, 0xFF, 0xFF, 0xFF)),
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(nameText, 0);

            var timeText = new TextBlock
            {
                Tag = "TimeText",
                Foreground = new SolidColorBrush(Color.FromArgb(0x88, 0xFF, 0xFF, 0xFF)),
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            Grid.SetColumn(timeText, 1);

            var pinBadge = new TextBlock
            {
                Text = isPinned ? "Pinned" : "+ Pin",
                Foreground = isPinned
                    ? new SolidColorBrush(Color.FromRgb(0x4A, 0x90, 0xE2))
                    : new SolidColorBrush(Color.FromArgb(0xAA, 0xFF, 0xFF, 0xFF)),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(pinBadge, 2);

            grid.Children.Add(nameText);
            grid.Children.Add(timeText);
            grid.Children.Add(pinBadge);
            row.Child = grid;

            var capturedId = id;
            row.MouseLeftButtonUp += (_, _) => TogglePinTimeZone(capturedId);
            TimezoneDropdownList.Children.Add(row);
        }

        UpdateWorldClockTimes();
    }

    private void UpdateWorldClockTimes()
    {
        var utcNow = DateTime.UtcNow;
        var localDate = DateTime.Now.Date;

        void UpdatePanel(Panel panel)
        {
            foreach (var child in panel.Children)
            {
                if (child is not Border row || row.Tag is not string tzId) continue;
                if (row.Child is not Grid grid) continue;

                var timeText = grid.Children.OfType<TextBlock>().FirstOrDefault(t => Equals(t.Tag, "TimeText"));
                if (timeText == null) continue;

                try
                {
                    var tz = TimeZoneInfo.FindSystemTimeZoneById(tzId);
                    var tzTime = TimeZoneInfo.ConvertTimeFromUtc(utcNow, tz);
                    int dayDiff = (tzTime.Date - localDate).Days;
                    string suffix = dayDiff > 0 ? $" +{dayDiff}d" : dayDiff < 0 ? $" {dayDiff}d" : "";
                    string fmt = ConfigService.Current.Use24HourTime ? "HH:mm" : "h:mm tt";
                    timeText.Text = $"{tzTime.ToString(fmt)}{suffix}";
                }
                catch
                {
                    timeText.Text = "--:--";
                }
            }
        }

        UpdatePanel(PinnedClocksPanel);
        UpdatePanel(TimezoneDropdownList);
    }

    private void PrevMonthBtn_Click(object sender, MouseButtonEventArgs e)
    {
        _displayMonth = _displayMonth.AddMonths(-1);
        RenderCalendar();
    }

    private void NextMonthBtn_Click(object sender, MouseButtonEventArgs e)
    {
        _displayMonth = _displayMonth.AddMonths(1);
        RenderCalendar();
    }

    private void TodayBtn_Click(object sender, MouseButtonEventArgs e)
    {
        _displayMonth = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1);
        _selectedDate = DateTime.Today;
        RenderCalendar();
    }

    private void TimeFormatBtn_Click(object sender, MouseButtonEventArgs e)
    {
        var cfg = ConfigService.Current;
        cfg.Use24HourTime = !cfg.Use24HourTime;
        ConfigService.Save(cfg);
        TimeFormatLabel.Text = cfg.Use24HourTime ? "24h" : "12h";
        UpdateLiveClocks();
    }

    private void CopyDateBtn_Click(object sender, MouseButtonEventArgs e)
    {
        try
        {
            Clipboard.SetText(DateTime.Now.ToString("yyyy-MM-dd"));
            CopyDateLabel.Text = "Copied!";
            var resetTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            resetTimer.Tick += (_, _) =>
            {
                resetTimer.Stop();
                CopyDateLabel.Text = "Copy Date";
            };
            resetTimer.Start();
        }
        catch
        {
            // Ignore clipboard lock errors
        }
    }

    private void TimezoneDropdownBtn_Click(object sender, MouseButtonEventArgs e)
    {
        _isDropdownOpen = !_isDropdownOpen;
        TimezoneDropdownPanel.Visibility = _isDropdownOpen ? Visibility.Visible : Visibility.Collapsed;
        TimezoneDropdownLabel.Text = _isDropdownOpen ? "Pick Timezones ▴" : "Pick Timezones ▾";
        if (_ownerPill != null)
        {
            UpdateLayout();
            PositionAbovePill(_ownerPill);
        }
    }

    private void TimezoneScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        TimezoneScroll.ScrollToVerticalOffset(TimezoneScroll.VerticalOffset - (e.Delta / 4.0));
        e.Handled = true;
    }

    private void Window_Deactivated(object sender, EventArgs e)
    {
        _lastDeactivatedUtc = DateTime.UtcNow;
        SafeClose();
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) SafeClose();
    }
}

