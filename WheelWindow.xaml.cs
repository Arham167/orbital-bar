using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Taskbar.Services;

namespace Taskbar;

public partial class WheelWindow : Window
{
    private sealed record WheelSlot(
        string Label,
        PinnedApp? Pinned,
        IntPtr Hwnd,
        int Pid,
        ImageSource? Icon,
        bool IsGroup = false,
        string? GroupName = null);

    private readonly List<WheelSlot> _slots = new();
    private readonly List<System.Windows.Shapes.Path> _wedgePaths = new();
    private readonly List<FrameworkElement> _slotIconContainers = new();
    private string? _currentGroup;
    private System.Windows.Threading.DispatcherTimer? _groupHoverTimer;
    private string? _pendingHoverGroup;
    private bool _pendingHoverBack;
    private int _chargingSlotIndex = -1;
    private bool _isContextMenuOpen;
    private System.Windows.Point _lastHoverMovePos;
    private int _selectedIndex = -1;
    private int _dragIndex = -1;
    private int _dragHoverIndex = -1;
    private List<WheelSlot>? _dragOriginalSlots;
    private System.Windows.Controls.Border? _dragFloatingVisual;

    // Live DWM window preview state
    private System.Windows.Threading.DispatcherTimer? _previewHoverTimer;
    private IntPtr _pendingPreviewHwnd = IntPtr.Zero;
    private string _pendingPreviewTitle = string.Empty;
    private int _pendingPreviewIndex = -1;
    private IntPtr _previewThumbId = IntPtr.Zero;
    private IntPtr _activePreviewHwnd = IntPtr.Zero;
    private Window? _previewWindow;
    private System.Windows.Controls.Border? _previewFrame;
    private System.Windows.Controls.TextBlock? _previewTitleBlock;

    public WheelWindow()
    {
        InitializeComponent();
        MouseMove += OnMouseMove;
        PreviewMouseDown += (_, _) =>
        {
            CancelGroupHover();
            HideWindowPreview();
        };
        MouseDown += OnMouseDown;
        MouseLeftButtonUp += OnMouseLeftButtonUp;
        Closed += (_, _) => HideWindowPreview();
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is bool visible && !visible)
                HideWindowPreview();
        };
    }

    public void OpenWheel()
    {
        Left = (SystemParameters.PrimaryScreenWidth - Width) / 2.0;
        Top = (SystemParameters.PrimaryScreenHeight - Height) / 2.0;
        _currentGroup = null;
        _selectedIndex = -1;
        BuildSlots();
        RenderWheel();
        Show();
        Activate();
        UpdateSelectionFromCursor();

        var fadeEase = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
        var springEase = new System.Windows.Media.Animation.BackEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut, Amplitude = 0.22 };
        WheelRoot.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)) { EasingFunction = fadeEase });
        WheelScale.BeginAnimation(ScaleTransform.ScaleXProperty, new System.Windows.Media.Animation.DoubleAnimation(0.86, 1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = springEase });
        WheelScale.BeginAnimation(ScaleTransform.ScaleYProperty, new System.Windows.Media.Animation.DoubleAnimation(0.86, 1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = springEase });
    }

    public void CloseAndActivate()
    {
        _groupHoverTimer?.Stop();
        HideWindowPreview();
        if (!IsVisible) return;
        UpdateSelectionFromCursor();

        if (_selectedIndex >= 0 && _selectedIndex < _slots.Count)
        {
            var slot = _slots[_selectedIndex];
            if (slot.Label == "Desktop" && slot.Pinned == null && slot.Hwnd == IntPtr.Zero)
            {
                Close();
                // Win + D minimizes all windows to show Desktop
                keybd_event(0x5B, 0, 0, UIntPtr.Zero);
                keybd_event(0x44, 0, 0, UIntPtr.Zero);
                keybd_event(0x44, 0, 0x0002, UIntPtr.Zero);
                keybd_event(0x5B, 0, 0x0002, UIntPtr.Zero);
                return;
            }
            else if (slot.Pinned != null)
            {
                if (slot.Hwnd == IntPtr.Zero) Close();
                PinnedAppsService.LaunchOrFocus(slot.Pinned, slot.Hwnd);
            }
            else if (slot.Hwnd != IntPtr.Zero)
            {
                PinnedAppsService.LaunchOrFocus(new PinnedApp { Label = slot.Label }, slot.Hwnd);
            }
        }

        Close();
    }

    private void BuildSlots()
    {
        _slots.Clear();
        var pinned = PinnedAppsService.Load();
        var openWindows = EnumerateOpenWindows();

        // Add pinned apps first: Pass 0 = exact AUMID match; Pass 1 = ExePath + Args/RelaunchCommand match; Pass 2 = exeName fallback
        var matchedHwnds = new HashSet<IntPtr>();
        var windowAumids = new Dictionary<IntPtr, string>();
        string GetCachedAumid(IntPtr hwnd) =>
            windowAumids.TryGetValue(hwnd, out var a) ? a : (windowAumids[hwnd] = GetWindowAppUserModelId(hwnd));

        var seenGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var app in pinned)
        {
            if (_slots.Count >= 12) break;
            if (_currentGroup != null && !app.Group.Equals(_currentGroup, StringComparison.OrdinalIgnoreCase))
                continue;
            string exeName = System.IO.Path.GetFileNameWithoutExtension(app.ExePath);
            IntPtr foundHwnd = IntPtr.Zero;
            int foundPid = 0;

            // Pass 0: Exact AUMID match (handles multi-profile browsers & UWP apps cleanly)
            if (!string.IsNullOrWhiteSpace(app.Aumid))
            {
                foreach (var ow in openWindows)
                {
                    if (matchedHwnds.Contains(ow.hwnd)) continue;
                    string aumid = GetCachedAumid(ow.hwnd);
                    if (!string.IsNullOrEmpty(aumid) && aumid.Equals(app.Aumid, StringComparison.OrdinalIgnoreCase))
                    {
                        foundHwnd = ow.hwnd;
                        foundPid = ow.pid;
                        matchedHwnds.Add(ow.hwnd);
                        break;
                    }
                }
            }

            // Pass 1: Exact ExePath + Args / RelaunchCommand match
            if (foundHwnd == IntPtr.Zero)
            {
                foreach (var ow in openWindows)
                {
                    if (matchedHwnds.Contains(ow.hwnd)) continue;
                    bool exeMatch = !string.IsNullOrEmpty(app.ExePath) &&
                                    ow.exePath.Equals(app.ExePath, StringComparison.OrdinalIgnoreCase);
                    if (!exeMatch) continue;

                    if (!string.IsNullOrWhiteSpace(app.Args))
                    {
                        string aumid = GetCachedAumid(ow.hwnd);
                        string? profDir = ExtractProfileDir(app.Args);
                        if (profDir != null)
                        {
                            string relaunch = GetWindowRelaunchCommand(ow.hwnd);
                            string? relaunchProf = ExtractProfileDir(relaunch);
                            if (relaunchProf != null)
                            {
                                if (!relaunchProf.Equals(profDir, StringComparison.OrdinalIgnoreCase))
                                    continue;
                            }
                            else if (!string.IsNullOrEmpty(aumid))
                            {
                                bool aumidMatches = aumid.Contains(profDir.Replace(" ", ""), StringComparison.OrdinalIgnoreCase) ||
                                                    aumid.Contains(profDir, StringComparison.OrdinalIgnoreCase) ||
                                                    (profDir.Equals("Default", StringComparison.OrdinalIgnoreCase) &&
                                                     !aumid.Contains("Profile", StringComparison.OrdinalIgnoreCase));
                                if (!aumidMatches) continue;
                            }
                        }
                        else
                        {
                            var cmdArgs = GetCachedCommandLineArgs(ow.pid, ow.exePath);
                            if (!cmdArgs.Contains(app.Args, StringComparison.OrdinalIgnoreCase)) continue;
                        }
                    }

                    foundHwnd = ow.hwnd;
                    foundPid = ow.pid;
                    matchedHwnds.Add(ow.hwnd);
                    break;
                }
            }

            // Pass 2: Exe-name fallback (only if no Args were specified on the pin)
            if (foundHwnd == IntPtr.Zero && string.IsNullOrWhiteSpace(app.Args))
            {
                foreach (var ow in openWindows)
                {
                    if (!matchedHwnds.Contains(ow.hwnd) &&
                        ow.procName.Equals(exeName, StringComparison.OrdinalIgnoreCase))
                    {
                        foundHwnd = ow.hwnd;
                        foundPid = ow.pid;
                        matchedHwnds.Add(ow.hwnd);
                        break;
                    }
                }
            }

            // Pass 3: Window title fallback (handles UWP apps where ExePath is explorer.exe or AUMID is missing)
            if (foundHwnd == IntPtr.Zero && string.IsNullOrWhiteSpace(app.Args) && !string.IsNullOrWhiteSpace(app.Label))
            {
                foreach (var ow in openWindows)
                {
                    if (!matchedHwnds.Contains(ow.hwnd) &&
                        (ow.title.Equals(app.Label, StringComparison.OrdinalIgnoreCase) ||
                         ow.title.StartsWith(app.Label + " ", StringComparison.OrdinalIgnoreCase) ||
                         ow.title.StartsWith(app.Label + " -", StringComparison.OrdinalIgnoreCase)))
                    {
                        foundHwnd = ow.hwnd;
                        foundPid = ow.pid;
                        matchedHwnds.Add(ow.hwnd);
                        break;
                    }
                }
            }

            if (_currentGroup == null && !string.IsNullOrWhiteSpace(app.Group))
            {
                if (seenGroups.Add(app.Group))
                {
                    _slots.Add(new WheelSlot(
                        app.Group,
                        null,
                        foundHwnd,
                        foundPid,
                        PinnedAppsService.GetIcon(app.ExePath),
                        IsGroup: true,
                        GroupName: app.Group));
                }
                continue;
            }

            var pinnedIcon = PinnedAppsService.GetIcon(app.ExePath);
            if (pinnedIcon == null && !string.IsNullOrWhiteSpace(app.Aumid))
                pinnedIcon = PinnedAppsService.GetIconForAumid(app.Aumid);

            _slots.Add(new WheelSlot(app.Label, app, foundHwnd, foundPid, pinnedIcon));
        }

        if (_currentGroup == null)
        {
            // Add remaining open unpinned windows up to 12 total (deduplicate by Hwnd, Aumid, or ExePath)
            var seenAumids = new HashSet<string>(
                _slots.Where(s => !string.IsNullOrWhiteSpace(s.Pinned?.Aumid)).Select(s => s.Pinned!.Aumid),
                StringComparer.OrdinalIgnoreCase);
            var seenExePaths = new HashSet<string>(
                _slots.Where(s => !string.IsNullOrWhiteSpace(s.Pinned?.ExePath) && string.IsNullOrWhiteSpace(s.Pinned?.Args))
                      .Select(s => s.Pinned!.ExePath),
                StringComparer.OrdinalIgnoreCase);

            foreach (var ow in openWindows)
            {
                if (_slots.Count >= 12) break;
                if (matchedHwnds.Contains(ow.hwnd)) continue;

                string aumid = GetCachedAumid(ow.hwnd);
                if (!string.IsNullOrEmpty(aumid) && !seenAumids.Add(aumid)) continue;
                if (string.IsNullOrEmpty(aumid) && !string.IsNullOrEmpty(ow.exePath) && !seenExePaths.Add(ow.exePath)) continue;

                var icon = PinnedAppsService.GetIcon(ow.exePath);
                if (icon == null && !string.IsNullOrEmpty(aumid))
                    icon = PinnedAppsService.GetIconForAumid(aumid);

                _slots.Add(new WheelSlot(ow.title, null, ow.hwnd, ow.pid, icon));
            }

            // Always include Show Desktop at top center (index 0 = -90 deg)
            _slots.Insert(0, new WheelSlot("Desktop", null, IntPtr.Zero, 0, null));
        }
    }

    private void RenderWheel()
    {
        WheelCanvas.Children.Clear();
        _wedgePaths.Clear();
        _slotIconContainers.Clear();
        CenterLabel.Text = _currentGroup != null
            ? $"← {_currentGroup}"
            : (_slots.Count == 0 ? "Empty" : "Apps");

        if (_slots.Count == 0) return;

        double cx = Width / 2.0;
        double cy = Height / 2.0;
        double innerR = 82.0;
        double outerR = 204.0;
        double midR = (innerR + outerR) / 2.0;
        int n = _slots.Count;
        double sliceDeg = 360.0 / n;
        double gapDeg = n > 1 ? 3.5 : 0.0;

        for (int i = 0; i < n; i++)
        {
            double centerDeg = -90.0 + i * sliceDeg;
            double startRad = (centerDeg - sliceDeg / 2.0 + gapDeg / 2.0) * Math.PI / 180.0;
            double endRad = (centerDeg + sliceDeg / 2.0 - gapDeg / 2.0) * Math.PI / 180.0;

            var wedge = CreateWedgePath(cx, cy, innerR, outerR, startRad, endRad, _slots[i].Hwnd != IntPtr.Zero);
            WheelCanvas.Children.Add(wedge);
            _wedgePaths.Add(wedge);

            double midRad = centerDeg * Math.PI / 180.0;
            double x = cx + midR * Math.Cos(midRad);
            double y = cy + midR * Math.Sin(midRad);

            var slot = _slots[i];
            var stack = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                IsHitTestVisible = false,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new ScaleTransform(1.0, 1.0)
            };

            if (slot.IsGroup)
            {
                var badge = new System.Windows.Controls.Border
                {
                    Width = 30,
                    Height = 30,
                    CornerRadius = new CornerRadius(9),
                    Background = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(110, 255, 255, 255)),
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                if (slot.Icon != null)
                {
                    badge.Child = new Image
                    {
                        Source = slot.Icon,
                        Width = 20,
                        Height = 20,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                }
                else
                {
                    badge.Child = new TextBlock
                    {
                        Text = "📁",
                        FontSize = 14,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                }
                stack.Children.Add(badge);
            }
            else if (slot.Icon != null)
            {
                stack.Children.Add(new Image
                {
                    Source = slot.Icon,
                    Width = 28,
                    Height = 28,
                    HorizontalAlignment = HorizontalAlignment.Center
                });
            }

            var shortLabel = slot.Label.Length > 10 ? slot.Label[..9] + "…" : slot.Label;
            stack.Children.Add(new TextBlock
            {
                Text = slot.IsGroup ? $"▸ {shortLabel}" : shortLabel,
                Foreground = new SolidColorBrush(Color.FromArgb(240, 255, 255, 255)),
                FontSize = 10.5,
                FontWeight = slot.IsGroup ? FontWeights.SemiBold : FontWeights.Medium,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 3, 0, 0)
            });

            if (!slot.IsGroup && slot.Hwnd != IntPtr.Zero)
            {
                stack.Children.Add(new Ellipse
                {
                    Width = 5,
                    Height = 5,
                    Fill = new SolidColorBrush(Color.FromArgb(255, 74, 222, 128)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 3, 0, 0)
                });
            }

            stack.Measure(new Size(80, 60));
            Canvas.SetLeft(stack, x - stack.DesiredSize.Width / 2.0);
            Canvas.SetTop(stack, y - stack.DesiredSize.Height / 2.0);
            WheelCanvas.Children.Add(stack);
            _slotIconContainers.Add(stack);
        }
    }

    private static System.Windows.Shapes.Path CreateWedgePath(double cx, double cy, double rIn, double rOut, double startRad, double endRad, bool isOpen)
    {
        bool largeArc = (endRad - startRad) > Math.PI;
        var p1 = new Point(cx + rIn * Math.Cos(startRad), cy + rIn * Math.Sin(startRad));
        var p2 = new Point(cx + rOut * Math.Cos(startRad), cy + rOut * Math.Sin(startRad));
        var p3 = new Point(cx + rOut * Math.Cos(endRad), cy + rOut * Math.Sin(endRad));
        var p4 = new Point(cx + rIn * Math.Cos(endRad), cy + rIn * Math.Sin(endRad));

        var fig = new PathFigure { StartPoint = p1, IsClosed = true };
        fig.Segments.Add(new LineSegment(p2, true));
        fig.Segments.Add(new ArcSegment(p3, new Size(rOut, rOut), 0, largeArc, SweepDirection.Clockwise, true));
        fig.Segments.Add(new LineSegment(p4, true));
        fig.Segments.Add(new ArcSegment(p1, new Size(rIn, rIn), 0, largeArc, SweepDirection.Counterclockwise, true));

        var geom = new PathGeometry();
        geom.Figures.Add(fig);

        return new System.Windows.Shapes.Path
        {
            Data = geom,
            Fill = CreateWedgeBrush(false),
            Stroke = new SolidColorBrush(isOpen ? Color.FromArgb(140, 110, 200, 255) : Color.FromArgb(65, 255, 255, 255)),
            StrokeThickness = 1.2
        };
    }

    private static LinearGradientBrush CreateWedgeBrush(bool selected)
    {
        if (selected)
        {
            return new LinearGradientBrush(
                Color.FromArgb(205, 85, 165, 245),
                Color.FromArgb(165, 42, 100, 170),
                new Point(0, 0),
                new Point(1, 1));
        }

        return new LinearGradientBrush(
            Color.FromArgb(175, 38, 42, 54),
            Color.FromArgb(145, 17, 19, 25),
            new Point(0, 0),
            new Point(1, 1));
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        var pos = e.GetPosition(this);
        if (Math.Abs(pos.X - _lastHoverMovePos.X) > 4 || Math.Abs(pos.Y - _lastHoverMovePos.Y) > 4)
        {
            _lastHoverMovePos = pos;
            if (_groupHoverTimer != null && _groupHoverTimer.IsEnabled)
            {
                _groupHoverTimer.Stop();
                _groupHoverTimer.Start();
                StartGroupHoverCue();
            }
        }
        UpdateSelectionFromPoint(pos);
    }

    private void CancelGroupHover()
    {
        _groupHoverTimer?.Stop();
        _pendingHoverGroup = null;
        _pendingHoverBack = false;
        ResetGroupHoverCue();
    }

    private void StartGroupHoverCue()
    {
        ResetGroupHoverCue();
        var dur = TimeSpan.FromMilliseconds(300);
        if (_pendingHoverBack)
        {
            CenterLabel.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(1.0, 0.5, dur));
        }
        else if (!string.IsNullOrEmpty(_pendingHoverGroup) && _selectedIndex >= 0 && _selectedIndex < _slotIconContainers.Count)
        {
            _chargingSlotIndex = _selectedIndex;
            if (_slotIconContainers[_chargingSlotIndex].RenderTransform is ScaleTransform st)
            {
                var ease = new System.Windows.Media.Animation.SineEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseInOut };
                st.BeginAnimation(ScaleTransform.ScaleXProperty, new System.Windows.Media.Animation.DoubleAnimation(1.24, dur) { EasingFunction = ease });
                st.BeginAnimation(ScaleTransform.ScaleYProperty, new System.Windows.Media.Animation.DoubleAnimation(1.24, dur) { EasingFunction = ease });
            }
        }
    }

    private void ResetGroupHoverCue()
    {
        CenterLabel.BeginAnimation(OpacityProperty, null);
        CenterLabel.Opacity = 1.0;
        if (_chargingSlotIndex >= 0 && _chargingSlotIndex < _slotIconContainers.Count)
        {
            if (_slotIconContainers[_chargingSlotIndex].RenderTransform is ScaleTransform st)
            {
                double target = _chargingSlotIndex == _selectedIndex ? 1.12 : 1.0;
                st.BeginAnimation(ScaleTransform.ScaleXProperty, new System.Windows.Media.Animation.DoubleAnimation(target, TimeSpan.FromMilliseconds(100)));
                st.BeginAnimation(ScaleTransform.ScaleYProperty, new System.Windows.Media.Animation.DoubleAnimation(target, TimeSpan.FromMilliseconds(100)));
            }
        }
        _chargingSlotIndex = -1;
    }

    private System.Windows.Threading.DispatcherTimer CreateGroupHoverTimer()
    {
        var timer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(300)
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!IsVisible || _dragIndex >= 0 || _isContextMenuOpen ||
                Mouse.LeftButton == MouseButtonState.Pressed ||
                Mouse.RightButton == MouseButtonState.Pressed)
            {
                CancelGroupHover();
                return;
            }
            if (_pendingHoverBack)
            {
                _pendingHoverBack = false;
                _currentGroup = null;
            }
            else if (!string.IsNullOrEmpty(_pendingHoverGroup))
            {
                _currentGroup = _pendingHoverGroup;
                _pendingHoverGroup = null;
            }
            else
            {
                ResetGroupHoverCue();
                return;
            }
            ResetGroupHoverCue();
            _selectedIndex = -1;
            BuildSlots();
            RenderWheel();
            UpdateSelectionFromCursor();
        };
        return timer;
    }

    private void UpdateSelectionFromCursor()
    {
        if (!GetCursorPos(out var pt)) return;
        var pos = PointFromScreen(new Point(pt.X, pt.Y));
        UpdateSelectionFromPoint(pos);
    }

    private void UpdateSelectionFromPoint(Point pos)
    {
        if (_slots.Count == 0) return;

        double dx = pos.X - Width / 2.0;
        double dy = pos.Y - Height / 2.0;
        double dist = Math.Sqrt(dx * dx + dy * dy);

        int newIndex = -1;
        if (dist > 48)
        {
            double angle = Math.Atan2(dy, dx) + Math.PI / 2.0;
            if (angle < 0) angle += 2.0 * Math.PI;
            double step = 2.0 * Math.PI / _slots.Count;
            newIndex = (int)Math.Round(angle / step) % _slots.Count;
        }

        if (newIndex != _selectedIndex)
        {
            int prevIndex = _selectedIndex;
            _selectedIndex = newIndex;
            for (int i = 0; i < _wedgePaths.Count; i++)
            {
                _wedgePaths[i].Fill = CreateWedgeBrush(i == _selectedIndex);
            }

            if (prevIndex >= 0 && prevIndex < _slotIconContainers.Count &&
                _slotIconContainers[prevIndex].RenderTransform is ScaleTransform prevScale)
            {
                var easeOut = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
                var dur = TimeSpan.FromMilliseconds(110);
                prevScale.BeginAnimation(ScaleTransform.ScaleXProperty, new System.Windows.Media.Animation.DoubleAnimation(1.0, dur) { EasingFunction = easeOut });
                prevScale.BeginAnimation(ScaleTransform.ScaleYProperty, new System.Windows.Media.Animation.DoubleAnimation(1.0, dur) { EasingFunction = easeOut });
            }

            if (_selectedIndex >= 0 && _selectedIndex < _slotIconContainers.Count &&
                _slotIconContainers[_selectedIndex].RenderTransform is ScaleTransform nextScale)
            {
                var springEase = new System.Windows.Media.Animation.BackEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut, Amplitude = 0.3 };
                var dur = TimeSpan.FromMilliseconds(140);
                nextScale.BeginAnimation(ScaleTransform.ScaleXProperty, new System.Windows.Media.Animation.DoubleAnimation(1.12, dur) { EasingFunction = springEase });
                nextScale.BeginAnimation(ScaleTransform.ScaleYProperty, new System.Windows.Media.Animation.DoubleAnimation(1.12, dur) { EasingFunction = springEase });
            }

            if (_dragIndex < 0)
            {
                CenterLabel.Text = _selectedIndex >= 0
                    ? _slots[_selectedIndex].Label
                    : (_currentGroup != null ? $"← {_currentGroup}" : "Apps");

                CancelGroupHover();
                bool canHover = !_isContextMenuOpen &&
                                Mouse.LeftButton != MouseButtonState.Pressed &&
                                Mouse.RightButton != MouseButtonState.Pressed;
                if (canHover && _selectedIndex >= 0 && _slots[_selectedIndex].IsGroup && !string.IsNullOrEmpty(_slots[_selectedIndex].GroupName))
                {
                    HideWindowPreview();
                    _pendingHoverBack = false;
                    _pendingHoverGroup = _slots[_selectedIndex].GroupName;
                    _groupHoverTimer ??= CreateGroupHoverTimer();
                    _groupHoverTimer.Start();
                    StartGroupHoverCue();
                }
                else if (canHover && dist <= 48 && _currentGroup != null)
                {
                    HideWindowPreview();
                    _pendingHoverGroup = null;
                    _pendingHoverBack = true;
                    _groupHoverTimer ??= CreateGroupHoverTimer();
                    _groupHoverTimer.Start();
                    StartGroupHoverCue();
                }
                else if (canHover && _selectedIndex >= 0 && !_slots[_selectedIndex].IsGroup && _slots[_selectedIndex].Hwnd != IntPtr.Zero)
                {
                    ScheduleWindowPreview(_slots[_selectedIndex].Hwnd, _slots[_selectedIndex].Label, _selectedIndex);
                }
                else
                {
                    HideWindowPreview();
                }
            }
            else
            {
                HideWindowPreview();
            }
        }

        if (_dragIndex >= 0)
        {
            if (_dragFloatingVisual != null)
            {
                System.Windows.Controls.Canvas.SetLeft(_dragFloatingVisual, pos.X - 28);
                System.Windows.Controls.Canvas.SetTop(_dragFloatingVisual, pos.Y - 28);
            }

            if (dist <= 48)
            {
                if (_dragHoverIndex != -1)
                {
                    _dragHoverIndex = -1;
                    RestoreDragPreview();
                }
                CenterLabel.Text = "Cancel Move";
            }
            else if (newIndex >= 0 && newIndex < _slots.Count && (_slots[newIndex].Pinned != null || _slots[newIndex].IsGroup))
            {
                if (newIndex != _dragHoverIndex)
                {
                    _dragHoverIndex = newIndex;
                    ApplyDragInsertPreview(_dragIndex, _dragHoverIndex);
                }
                CenterLabel.Text = $"Drop at #{_dragHoverIndex + 1}";
            }
        }
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            var pos = e.GetPosition(this);
            double dx = pos.X - Width / 2.0;
            double dy = pos.Y - Height / 2.0;
            if (Math.Sqrt(dx * dx + dy * dy) <= 48 && _currentGroup != null)
            {
                _currentGroup = null;
                _selectedIndex = -1;
                BuildSlots();
                RenderWheel();
                UpdateSelectionFromCursor();
                e.Handled = true;
                return;
            }
        }

        if (_selectedIndex < 0 || _selectedIndex >= _slots.Count) return;
        var slot = _slots[_selectedIndex];

        if (e.ChangedButton == MouseButton.Left && (slot.Pinned != null || slot.IsGroup))
        {
            _groupHoverTimer?.Stop();
            _dragIndex = _selectedIndex;
            _dragHoverIndex = _selectedIndex;
            _dragOriginalSlots = new List<WheelSlot>(_slots);
            CreateDragFloatingVisual(slot, e.GetPosition(this));
            ApplyDragInsertPreview(_dragIndex, _dragHoverIndex);
            CaptureMouse();
            CenterLabel.Text = $"Move {slot.Label}...";
        }
        else if (e.ChangedButton == MouseButton.Middle && slot.Hwnd != IntPtr.Zero)
        {
            PostMessage(slot.Hwnd, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
            var closedHwnd = slot.Hwnd;
            _slots.RemoveAll(s => s.Hwnd == closedHwnd);
            RenderWheel();
            _ = System.Threading.Tasks.Task.Delay(180).ContinueWith(_ =>
                Dispatcher.BeginInvoke(() =>
                {
                    if (IsVisible)
                    {
                        BuildSlots();
                        RenderWheel();
                    }
                }));
        }
        else if (e.ChangedButton == MouseButton.Right)
        {
            _groupHoverTimer?.Stop();
            ShowSlotContextMenu(slot);
        }
    }

    private void CreateDragFloatingVisual(WheelSlot slot, Point pos)
    {
        RemoveDragFloatingVisual();
        var stack = new System.Windows.Controls.StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (slot.Icon != null)
        {
            stack.Children.Add(new System.Windows.Controls.Image
            {
                Source = slot.Icon,
                Width = 36,
                Height = 36,
                HorizontalAlignment = HorizontalAlignment.Center
            });
        }
        stack.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = slot.Label,
            Foreground = Brushes.White,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 3, 0, 0)
        });

        _dragFloatingVisual = new System.Windows.Controls.Border
        {
            Child = stack,
            Background = new SolidColorBrush(Color.FromArgb(200, 30, 36, 48)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(140, 96, 165, 250)),
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(8, 6, 8, 6),
            IsHitTestVisible = false,
            RenderTransform = new ScaleTransform(1.12, 1.12)
        };
        System.Windows.Controls.Canvas.SetLeft(_dragFloatingVisual, pos.X - 28);
        System.Windows.Controls.Canvas.SetTop(_dragFloatingVisual, pos.Y - 28);
        System.Windows.Controls.Panel.SetZIndex(_dragFloatingVisual, 999);
        WheelCanvas.Children.Add(_dragFloatingVisual);
    }

    private void RemoveDragFloatingVisual()
    {
        if (_dragFloatingVisual != null)
        {
            WheelCanvas.Children.Remove(_dragFloatingVisual);
            _dragFloatingVisual = null;
        }
    }

    private void RestoreDragPreview()
    {
        if (_dragOriginalSlots == null) return;
        _slots.Clear();
        _slots.AddRange(_dragOriginalSlots);
        RenderWheel();
        if (_dragFloatingVisual != null && !WheelCanvas.Children.Contains(_dragFloatingVisual))
        {
            WheelCanvas.Children.Add(_dragFloatingVisual);
        }
    }

    private void ApplyDragInsertPreview(int fromSlot, int toSlot)
    {
        if (_dragOriginalSlots == null) return;
        _slots.Clear();
        _slots.AddRange(_dragOriginalSlots);

        if (fromSlot >= 0 && fromSlot < _slots.Count && toSlot >= 0 && toSlot < _slots.Count)
        {
            var item = _slots[fromSlot];
            _slots.RemoveAt(fromSlot);
            _slots.Insert(toSlot, new WheelSlot("", item.Pinned, IntPtr.Zero, 0, null));
        }

        RenderWheel();
        if (toSlot >= 0 && toSlot < _wedgePaths.Count)
        {
            _wedgePaths[toSlot].Fill = new SolidColorBrush(Color.FromArgb(90, 59, 130, 246));
            _wedgePaths[toSlot].Stroke = new SolidColorBrush(Color.FromArgb(180, 96, 165, 250));
            _wedgePaths[toSlot].StrokeDashArray = new DoubleCollection { 3, 2 };
        }
        if (_dragFloatingVisual != null && !WheelCanvas.Children.Contains(_dragFloatingVisual))
        {
            WheelCanvas.Children.Add(_dragFloatingVisual);
        }
    }

    private void ShowSlotContextMenu(WheelSlot slot)
    {
        var menu = CreateDarkContextMenu();
        menu.Opened += (_, _) =>
        {
            _isContextMenuOpen = true;
            CancelGroupHover();
        };
        menu.Closed += (_, _) => _isContextMenuOpen = false;

        if (slot.IsGroup && !string.IsNullOrEmpty(slot.GroupName))
        {
            string oldGroup = slot.GroupName;
            var renameItem = CreateDarkMenuItem("Rename Group...");
            renameItem.Click += (_, _) =>
            {
                string? newName = PromptForGroupName("Rename Group", oldGroup);
                if (string.IsNullOrWhiteSpace(newName) || newName.Equals(oldGroup, StringComparison.OrdinalIgnoreCase))
                    return;
                var list = PinnedAppsService.Load();
                foreach (var p in list.Where(p => p.Group.Equals(oldGroup, StringComparison.OrdinalIgnoreCase)))
                    p.Group = newName.Trim();
                PinnedAppsService.Save(list);
                BuildSlots();
                RenderWheel();
                CenterLabel.Text = "Renamed!";
            };
            menu.Items.Add(renameItem);

            var ungroupItem = CreateDarkMenuItem("Ungroup All");
            ungroupItem.Click += (_, _) =>
            {
                var list = PinnedAppsService.Load();
                foreach (var p in list.Where(p => p.Group.Equals(oldGroup, StringComparison.OrdinalIgnoreCase)))
                    p.Group = "";
                PinnedAppsService.Save(list);
                BuildSlots();
                RenderWheel();
                CenterLabel.Text = "Ungrouped!";
            };
            menu.Items.Add(ungroupItem);
        }
        else if (slot.Pinned != null)
        {
            var allPins = PinnedAppsService.Load();
            var existingGroups = allPins
                .Select(p => p.Group)
                .Where(g => !string.IsNullOrWhiteSpace(g))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var newGroupItem = CreateDarkMenuItem("New Group...");
            newGroupItem.Click += (_, _) =>
            {
                string? groupName = PromptForGroupName("New Group");
                if (string.IsNullOrWhiteSpace(groupName)) return;
                SetAppGroup(slot.Pinned, groupName.Trim());
            };
            menu.Items.Add(newGroupItem);

            foreach (var grp in existingGroups)
            {
                if (grp.Equals(slot.Pinned.Group, StringComparison.OrdinalIgnoreCase)) continue;
                string targetGrp = grp;
                var grpItem = CreateDarkMenuItem($"Move to \"{targetGrp}\"");
                grpItem.Click += (_, _) => SetAppGroup(slot.Pinned, targetGrp);
                menu.Items.Add(grpItem);
            }

            if (!string.IsNullOrWhiteSpace(slot.Pinned.Group))
            {
                var topLevelItem = CreateDarkMenuItem("Remove from Group");
                topLevelItem.Click += (_, _) => SetAppGroup(slot.Pinned, "");
                menu.Items.Add(topLevelItem);
            }

            var unpinItem = CreateDarkMenuItem("Unpin from Wheel");
            unpinItem.Click += (_, _) =>
            {
                var list = PinnedAppsService.Load();
                list.RemoveAll(p => p.Label == slot.Pinned.Label &&
                                    p.ExePath == slot.Pinned.ExePath &&
                                    p.Args == slot.Pinned.Args &&
                                    p.Aumid == slot.Pinned.Aumid);
                PinnedAppsService.Save(list);
                BuildSlots();
                RenderWheel();
                CenterLabel.Text = "Unpinned!";
            };
            menu.Items.Add(unpinItem);

            if (!string.IsNullOrEmpty(slot.Pinned.ExePath) && File.Exists(slot.Pinned.ExePath))
            {
                var openLocItem = CreateDarkMenuItem("Open File Location");
                openLocItem.Click += (_, _) => OpenFileLocation(slot.Pinned.ExePath);
                menu.Items.Add(openLocItem);
            }
        }
        else if (slot.Pid > 0)
        {
            string exe = "";
            try
            {
                using var proc = Process.GetProcessById(slot.Pid);
                exe = proc.MainModule?.FileName ?? "";
            }
            catch { }

            if (!string.IsNullOrEmpty(exe))
            {
                var pinItem = CreateDarkMenuItem("Pin to Wheel");
                pinItem.Click += (_, _) => PinSlot(slot, exe);
                menu.Items.Add(pinItem);

                if (File.Exists(exe))
                {
                    var openLocItem = CreateDarkMenuItem("Open File Location");
                    openLocItem.Click += (_, _) => OpenFileLocation(exe);
                    menu.Items.Add(openLocItem);
                }
            }
        }

        if (menu.Items.Count > 0)
        {
            menu.IsOpen = true;
        }
    }

    private void SetAppGroup(PinnedApp target, string groupName)
    {
        var list = PinnedAppsService.Load();
        var match = list.FirstOrDefault(p => p.Label == target.Label &&
                                             p.ExePath == target.ExePath &&
                                             p.Args == target.Args &&
                                             p.Aumid == target.Aumid);
        if (match != null)
        {
            match.Group = groupName;
            PinnedAppsService.Save(list);
            BuildSlots();
            RenderWheel();
            CenterLabel.Text = string.IsNullOrEmpty(groupName) ? "Moved to Top" : $"→ {groupName}";
        }
    }

    private string? PromptForGroupName(string title, string initialValue = "")
    {
        string? result = null;
        var dlg = new Window
        {
            Title = title,
            Width = 300,
            Height = 140,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            Topmost = true,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize
        };

        var root = new System.Windows.Controls.Border
        {
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(Color.FromArgb(245, 24, 25, 32)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16)
        };

        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = Brushes.White,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 10)
        });

        var box = new System.Windows.Controls.TextBox
        {
            Text = initialValue,
            Background = new SolidColorBrush(Color.FromArgb(255, 36, 38, 48)),
            Foreground = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 5, 8, 5),
            FontSize = 12.5,
            CaretBrush = Brushes.White
        };
        stack.Children.Add(box);

        var btnRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };

        var cancelBtn = new System.Windows.Controls.Button
        {
            Content = "Cancel",
            Width = 68,
            Height = 26,
            Margin = new Thickness(0, 0, 8, 0),
            Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand
        };
        cancelBtn.Click += (_, _) => dlg.Close();

        var okBtn = new System.Windows.Controls.Button
        {
            Content = "Save",
            Width = 68,
            Height = 26,
            Background = new SolidColorBrush(Color.FromArgb(255, 59, 130, 246)),
            Foreground = Brushes.White,
            FontWeight = FontWeights.SemiBold,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand
        };
        okBtn.Click += (_, _) =>
        {
            result = box.Text;
            dlg.Close();
        };

        btnRow.Children.Add(cancelBtn);
        btnRow.Children.Add(okBtn);
        stack.Children.Add(btnRow);
        root.Child = stack;
        dlg.Content = root;

        dlg.Loaded += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                result = box.Text;
                dlg.Close();
            }
            else if (e.Key == Key.Escape)
            {
                dlg.Close();
            }
        };

        dlg.ShowDialog();
        return result;
    }

    private void PinSlot(WheelSlot slot, string exe)
    {
        try
        {
            using var proc = Process.GetProcessById(slot.Pid);
            string aumid = slot.Hwnd != IntPtr.Zero ? GetWindowAppUserModelId(slot.Hwnd) : "";
            string relaunch = slot.Hwnd != IntPtr.Zero ? GetWindowRelaunchCommand(slot.Hwnd) : "";
            string relaunchName = slot.Hwnd != IntPtr.Zero ? GetWindowRelaunchDisplayName(slot.Hwnd) : "";
            string args = ExtractArgsFromCommandLine(relaunch);
            if (string.IsNullOrWhiteSpace(args))
                args = GetCachedCommandLineArgs(slot.Pid, exe);

            string label = slot.Label;
            if (!string.IsNullOrWhiteSpace(relaunchName) && !relaunchName.StartsWith('@'))
            {
                label = relaunchName;
            }
            else if (ExtractProfileDir(args) is string profDir)
            {
                label = $"{proc.ProcessName} ({profDir})";
            }
            else
            {
                label = GetFriendlyAppName(exe, slot.Label);
            }

            var list = PinnedAppsService.Load();
            list.Add(new PinnedApp
            {
                Label = label,
                ExePath = exe,
                Args = args,
                Aumid = aumid
            });
            PinnedAppsService.Save(list);
            BuildSlots();
            RenderWheel();
            CenterLabel.Text = "Pinned!";
        }
        catch
        {
            // Ignore inaccessible process
        }
    }

    private static string GetFriendlyAppName(string exePath, string fallback)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(exePath);
            if (!string.IsNullOrWhiteSpace(info.FileDescription))
                return info.FileDescription.Trim();
            if (!string.IsNullOrWhiteSpace(info.ProductName))
                return info.ProductName.Trim();
        }
        catch { }

        string name = System.IO.Path.GetFileNameWithoutExtension(exePath);
        return string.IsNullOrWhiteSpace(name) ? fallback : name;
    }

    private static void OpenFileLocation(string exePath)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{exePath}\"") { UseShellExecute = true });
        }
        catch { }
    }

    private static System.Windows.Controls.ContextMenu CreateDarkContextMenu()
    {
        var template = new System.Windows.Controls.ControlTemplate(typeof(System.Windows.Controls.ContextMenu));
        var borderFactory = new FrameworkElementFactory(typeof(System.Windows.Controls.Border));
        borderFactory.SetValue(System.Windows.Controls.Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(242, 18, 20, 27)));
        borderFactory.SetValue(System.Windows.Controls.Border.BorderBrushProperty, new SolidColorBrush(Color.FromArgb(55, 255, 255, 255)));
        borderFactory.SetValue(System.Windows.Controls.Border.BorderThicknessProperty, new Thickness(1));
        borderFactory.SetValue(System.Windows.Controls.Border.CornerRadiusProperty, new CornerRadius(10));
        borderFactory.SetValue(System.Windows.Controls.Border.PaddingProperty, new Thickness(4));

        var presenterFactory = new FrameworkElementFactory(typeof(System.Windows.Controls.ItemsPresenter));
        borderFactory.AppendChild(presenterFactory);
        template.VisualTree = borderFactory;

        return new System.Windows.Controls.ContextMenu
        {
            Template = template,
            HasDropShadow = true
        };
    }

    private static System.Windows.Controls.MenuItem CreateDarkMenuItem(string header)
    {
        var template = new System.Windows.Controls.ControlTemplate(typeof(System.Windows.Controls.MenuItem));
        var borderFactory = new FrameworkElementFactory(typeof(System.Windows.Controls.Border));
        borderFactory.Name = "ItemBorder";
        borderFactory.SetValue(System.Windows.Controls.Border.BackgroundProperty, Brushes.Transparent);
        borderFactory.SetValue(System.Windows.Controls.Border.CornerRadiusProperty, new CornerRadius(6));
        borderFactory.SetValue(System.Windows.Controls.Border.PaddingProperty, new Thickness(12, 7, 12, 7));

        var contentFactory = new FrameworkElementFactory(typeof(System.Windows.Controls.ContentPresenter));
        contentFactory.SetValue(System.Windows.Controls.ContentPresenter.ContentSourceProperty, "Header");
        borderFactory.AppendChild(contentFactory);
        template.VisualTree = borderFactory;

        var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hoverTrigger.Setters.Add(new Setter(System.Windows.Controls.Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(45, 255, 255, 255)), "ItemBorder"));
        template.Triggers.Add(hoverTrigger);

        return new System.Windows.Controls.MenuItem
        {
            Header = header,
            Foreground = new SolidColorBrush(Color.FromRgb(243, 244, 246)),
            FontSize = 12.5,
            Template = template,
            Cursor = Cursors.Hand
        };
    }

    private void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragIndex < 0) return;
        int from = _dragIndex;
        int to = _dragHoverIndex;
        var origSlots = _dragOriginalSlots;
        _dragIndex = -1;
        _dragHoverIndex = -1;
        _dragOriginalSlots = null;
        RemoveDragFloatingVisual();
        ReleaseMouseCapture();

        if (to == from && origSlots != null && from < origSlots.Count &&
            origSlots[from].IsGroup && !string.IsNullOrEmpty(origSlots[from].GroupName))
        {
            _currentGroup = origSlots[from].GroupName;
            _selectedIndex = -1;
            BuildSlots();
            RenderWheel();
            UpdateSelectionFromCursor();
            return;
        }

        if (to >= 0 && to != from && origSlots != null &&
            from < origSlots.Count && to < origSlots.Count &&
            (origSlots[from].Pinned != null || origSlots[from].IsGroup) &&
            (origSlots[to].Pinned != null || origSlots[to].IsGroup))
        {
            var list = PinnedAppsService.Load();
            List<PinnedApp> movingItems;
            if (origSlots[from].IsGroup && !string.IsNullOrEmpty(origSlots[from].GroupName))
            {
                movingItems = list.Where(p => p.Group.Equals(origSlots[from].GroupName, StringComparison.OrdinalIgnoreCase)).ToList();
            }
            else if (origSlots[from].Pinned != null)
            {
                var pFrom = origSlots[from].Pinned!;
                int idxFrom = list.FindIndex(p => p.Label == pFrom.Label && p.ExePath == pFrom.ExePath && p.Args == pFrom.Args);
                movingItems = idxFrom >= 0 ? new List<PinnedApp> { list[idxFrom] } : new List<PinnedApp>();
            }
            else
            {
                movingItems = new List<PinnedApp>();
            }

            PinnedApp? targetItem = null;
            if (origSlots[to].IsGroup && !string.IsNullOrEmpty(origSlots[to].GroupName))
            {
                targetItem = from < to
                    ? list.LastOrDefault(p => p.Group.Equals(origSlots[to].GroupName, StringComparison.OrdinalIgnoreCase))
                    : list.FirstOrDefault(p => p.Group.Equals(origSlots[to].GroupName, StringComparison.OrdinalIgnoreCase));
            }
            else if (origSlots[to].Pinned != null)
            {
                var pTo = origSlots[to].Pinned!;
                targetItem = list.FirstOrDefault(p => p.Label == pTo.Label && p.ExePath == pTo.ExePath && p.Args == pTo.Args);
            }

            if (movingItems.Count > 0 && targetItem != null && !movingItems.Contains(targetItem))
            {
                foreach (var m in movingItems) list.Remove(m);
                int insertIdx = list.IndexOf(targetItem);
                if (insertIdx >= 0)
                {
                    if (from < to) insertIdx++;
                    list.InsertRange(insertIdx, movingItems);
                    PinnedAppsService.Save(list);
                    BuildSlots();
                    RenderWheel();
                    CenterLabel.Text = "Reordered!";
                    return;
                }
            }
        }

        if (origSlots != null)
        {
            _slots.Clear();
            _slots.AddRange(origSlots);
            RenderWheel();
            CenterLabel.Text = to < 0 ? "Cancelled" : "Apps";
        }
    }

    private static List<(IntPtr hwnd, int pid, string procName, string exePath, string title)> EnumerateOpenWindows()
    {
        var result = new List<(IntPtr, int, string, string, string)>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            if (DwmGetWindowAttribute(hwnd, 14 /* DWMWA_CLOAKED */, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;
            int len = GetWindowTextLength(hwnd);
            if (len == 0) return true;

            var sb = new StringBuilder(len + 1);
            GetWindowText(hwnd, sb, sb.Capacity);
            string title = sb.ToString();
            if (string.IsNullOrWhiteSpace(title) ||
                title == "Taskbar" ||
                title == "AppWheel" ||
                title == "Program Manager" ||
                title == "Windows Input Experience") return true;

            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || pid == (uint)Environment.ProcessId) return true;

            if (GetWindow(hwnd, 4 /* GW_OWNER */) != IntPtr.Zero) return true;
            const int GWL_EXSTYLE = -20;
            const int WS_EX_TOOLWINDOW = 0x00000080;
            if ((GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) != 0) return true;

            if (GetWindowRect(hwnd, out var rect) && (rect.Right - rect.Left <= 0 || rect.Bottom - rect.Top <= 0))
                return true;

            try
            {
                using var proc = Process.GetProcessById((int)pid);
                int resolvedPid = (int)pid;
                string resolvedProcName = proc.ProcessName;
                string exe = TryGetProcessExePath(proc, resolvedPid);

                // For UWP ApplicationFrameHost windows, resolve the hosted child process
                if (resolvedProcName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
                {
                    int childPid = 0;
                    EnumChildWindows(hwnd, (childHwnd, _) =>
                    {
                        GetWindowThreadProcessId(childHwnd, out uint cPid);
                        if (cPid != 0 && cPid != pid)
                        {
                            childPid = (int)cPid;
                            return false;
                        }
                        return true;
                    }, IntPtr.Zero);

                    if (childPid != 0)
                    {
                        try
                        {
                            using var childProc = Process.GetProcessById(childPid);
                            resolvedPid = childPid;
                            resolvedProcName = childProc.ProcessName;
                            var childExe = TryGetProcessExePath(childProc, childPid);
                            if (!string.IsNullOrEmpty(childExe)) exe = childExe;
                        }
                        catch { }
                    }
                }

                result.Add((hwnd, resolvedPid, resolvedProcName, exe, title));
            }
            catch
            {
                // Even if Process.GetProcessById fails, still surface the window by title
                result.Add((hwnd, (int)pid, "", "", title));
            }
            return true;
        }, IntPtr.Zero);

        return result;
    }

    private static string TryGetProcessExePath(Process proc, int pid)
    {
        try
        {
            return proc.MainModule?.FileName ?? "";
        }
        catch
        {
            IntPtr hProc = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
            if (hProc == IntPtr.Zero) return "";
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                if (QueryFullProcessImageName(hProc, 0, sb, ref size))
                    return sb.ToString();
            }
            finally
            {
                CloseHandle(hProc);
            }
            return "";
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    private static string? ExtractProfileDir(string args)
    {
        const string flag = "--profile-directory=";
        int idx = args.IndexOf(flag, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        string rest = args[(idx + flag.Length)..].TrimStart();
        return rest.StartsWith('"')
            ? rest[1..Math.Max(1, rest.IndexOf('"', 1))]
            : rest.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
    }

    private static string GetWindowAppUserModelId(IntPtr hwnd) => GetWindowPropertyString(hwnd, 5);

    private static string GetWindowRelaunchCommand(IntPtr hwnd) => GetWindowPropertyString(hwnd, 2);

    private static string GetWindowRelaunchDisplayName(IntPtr hwnd) => GetWindowPropertyString(hwnd, 4);

    private static string ExtractArgsFromCommandLine(string cmdLine)
    {
        if (string.IsNullOrWhiteSpace(cmdLine)) return "";
        cmdLine = cmdLine.Trim();
        if (cmdLine.StartsWith('"'))
        {
            int endQuote = cmdLine.IndexOf('"', 1);
            return endQuote > 0 ? cmdLine[(endQuote + 1)..].Trim() : "";
        }
        int space = cmdLine.IndexOf(' ');
        return space > 0 ? cmdLine[(space + 1)..].Trim() : "";
    }

    private static string GetWindowPropertyString(IntPtr hwnd, uint propertyId)
    {
        try
        {
            var iid = new Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"); // IPropertyStore
            if (SHGetPropertyStoreForWindow(hwnd, ref iid, out var store) != 0 || store == null)
                return "";
            try
            {
                var key = new PROPERTYKEY { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = propertyId };
                store.GetValue(ref key, out var pv);
                try
                {
                    return pv.vt == 31 /* VT_LPWSTR */ && pv.pwszVal != IntPtr.Zero
                        ? Marshal.PtrToStringUni(pv.pwszVal) ?? ""
                        : "";
                }
                finally
                {
                    PropVariantClear(ref pv);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(store);
            }
        }
        catch
        {
            return "";
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPVARIANT
    {
        public ushort vt;
        public ushort wReserved1;
        public ushort wReserved2;
        public ushort wReserved3;
        public IntPtr pwszVal;
        public IntPtr padding;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        int GetCount(out uint cProps);
        int GetAt(uint iProp, out PROPERTYKEY pkey);
        int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
        int SetValue(ref PROPERTYKEY key, ref PROPVARIANT pv);
        int Commit();
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid riid, out IPropertyStore ppv);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT pvar);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(int Pid, DateTime StartTimeUtc), string> CmdLineCache = new();

    private static string GetCachedCommandLineArgs(int pid, string exePath)
    {
        DateTime startTimeUtc = DateTime.MinValue;
        try
        {
            using var proc = Process.GetProcessById(pid);
            startTimeUtc = proc.StartTime.ToUniversalTime();
        }
        catch { }

        return CmdLineCache.GetOrAdd((pid, startTimeUtc), key =>
        {
            var full = ReadProcessCommandLine(key.Pid);
            if (string.IsNullOrEmpty(full) || string.IsNullOrEmpty(exePath)) return full;
            int idx = full.IndexOf(exePath, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0) return full[(idx + exePath.Length)..].TrimStart(' ', '"');

            var fileName = System.IO.Path.GetFileName(exePath);
            idx = full.IndexOf(fileName, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0) return full[(idx + fileName.Length)..].TrimStart(' ', '"');

            var baseName = System.IO.Path.GetFileNameWithoutExtension(exePath);
            idx = full.IndexOf(baseName, StringComparison.OrdinalIgnoreCase);
            return idx >= 0 ? full[(idx + baseName.Length)..].TrimStart(' ', '"') : full;
        });
    }

    private static string ReadProcessCommandLine(int pid)
    {
        IntPtr hProc = OpenProcess(0x0410 /* PROCESS_QUERY_INFORMATION | PROCESS_VM_READ */, false, pid);
        if (hProc == IntPtr.Zero) return "";
        try
        {
            var pbi = new ProcessBasicInformation();
            if (NtQueryInformationProcess(hProc, 0, ref pbi, Marshal.SizeOf<ProcessBasicInformation>(), out _) != 0)
                return "";
            if (pbi.PebBaseAddress == IntPtr.Zero) return "";

            // PEB -> ProcessParameters (offset 0x20 on 64-bit)
            IntPtr procParamsPtr = ReadPtr(hProc, pbi.PebBaseAddress + 0x20);
            if (procParamsPtr == IntPtr.Zero) return "";

            // RTL_USER_PROCESS_PARAMETERS -> CommandLine UNICODE_STRING (offset 0x70 on 64-bit)
            var ustr = ReadStruct<UnicodeString>(hProc, procParamsPtr + 0x70);
            if (ustr.Length == 0 || ustr.Buffer == IntPtr.Zero) return "";

            byte[] buf = new byte[ustr.Length];
            if (!ReadProcessMemory(hProc, ustr.Buffer, buf, buf.Length, out _)) return "";
            return Encoding.Unicode.GetString(buf);
        }
        catch
        {
            return "";
        }
        finally
        {
            CloseHandle(hProc);
        }
    }

    private static IntPtr ReadPtr(IntPtr hProc, IntPtr addr)
    {
        byte[] buf = new byte[IntPtr.Size];
        return ReadProcessMemory(hProc, addr, buf, buf.Length, out _)
            ? (IntPtr)(IntPtr.Size == 8 ? BitConverter.ToInt64(buf, 0) : BitConverter.ToInt32(buf, 0))
            : IntPtr.Zero;
    }

    private static T ReadStruct<T>(IntPtr hProc, IntPtr addr) where T : struct
    {
        int size = Marshal.SizeOf<T>();
        byte[] buf = new byte[size];
        if (!ReadProcessMemory(hProc, addr, buf, size, out _)) return default;
        var handle = GCHandle.Alloc(buf, GCHandleType.Pinned);
        try { return Marshal.PtrToStructure<T>(handle.AddrOfPinnedObject()); }
        finally { handle.Free(); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        public IntPtr Reserved1;
        public IntPtr PebBaseAddress;
        public IntPtr Reserved2_0;
        public IntPtr Reserved2_1;
        public IntPtr UniqueProcessId;
        public IntPtr Reserved3;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, int dwSize, out IntPtr lpNumberOfBytesRead);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr processHandle, int processInformationClass, ref ProcessBasicInformation processInformation, int processInformationLength, out int returnLength);

    #region Live Window Preview (DWM Thumbnail)

    private void ScheduleWindowPreview(IntPtr hwnd, string title, int slotIndex)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
        {
            HideWindowPreview();
            return;
        }

        if (_activePreviewHwnd == hwnd && _previewWindow != null && _previewWindow.IsVisible)
            return;

        _pendingPreviewHwnd = hwnd;
        _pendingPreviewTitle = title;
        _pendingPreviewIndex = slotIndex;

        if (_previewHoverTimer == null)
        {
            _previewHoverTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(320)
            };
            _previewHoverTimer.Tick += (_, _) =>
            {
                _previewHoverTimer.Stop();
                if (!IsVisible || _dragIndex >= 0 || _isContextMenuOpen ||
                    (_groupHoverTimer != null && _groupHoverTimer.IsEnabled) ||
                    Mouse.LeftButton == MouseButtonState.Pressed ||
                    Mouse.RightButton == MouseButtonState.Pressed)
                {
                    return;
                }

                if (_pendingPreviewHwnd != IntPtr.Zero && _pendingPreviewIndex == _selectedIndex)
                {
                    ShowWindowPreview(_pendingPreviewHwnd, _pendingPreviewTitle, _pendingPreviewIndex);
                }
            };
        }

        _previewHoverTimer.Stop();
        _previewHoverTimer.Start();
    }

    private void ShowWindowPreview(IntPtr sourceHwnd, string title, int slotIndex)
    {
        if (!IsWindow(sourceHwnd))
        {
            HideWindowPreview();
            return;
        }

        var selfHwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (sourceHwnd == selfHwnd)
        {
            HideWindowPreview();
            return;
        }

        EnsurePreviewWindow();
        if (_previewWindow == null || _previewFrame == null || _previewTitleBlock == null) return;

        UnregisterPreviewThumbnail();

        var destHwnd = new System.Windows.Interop.WindowInteropHelper(_previewWindow).EnsureHandle();
        if (destHwnd == IntPtr.Zero) return;

        // Make preview window click-through & non-activating
        int exStyle = GetWindowLong(destHwnd, -20);
        SetWindowLong(destHwnd, -20, exStyle | 0x08000000 | 0x00000080 | 0x00000020); // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT

        if (DwmRegisterThumbnail(destHwnd, sourceHwnd, out IntPtr thumbId) != 0 || thumbId == IntPtr.Zero)
        {
            HideWindowPreview();
            return;
        }

        _previewThumbId = thumbId;
        _activePreviewHwnd = sourceHwnd;

        const double maxThumbW = 248.0;
        const double maxThumbH = 152.0;
        const double pad = 10.0;
        const double titleH = 24.0;

        double thumbW = maxThumbW;
        double thumbH = maxThumbH;
        if (DwmQueryThumbnailSourceSize(thumbId, out PSIZE srcSize) == 0 && srcSize.cx > 0 && srcSize.cy > 0)
        {
            double aspect = (double)srcSize.cx / srcSize.cy;
            if (maxThumbW / maxThumbH > aspect)
            {
                thumbH = maxThumbH;
                thumbW = Math.Max(120.0, thumbH * aspect);
            }
            else
            {
                thumbW = maxThumbW;
                thumbH = Math.Max(80.0, thumbW / aspect);
            }
        }

        double winW = thumbW + pad * 2;
        double winH = thumbH + pad * 2 + titleH;
        _previewWindow.Width = winW;
        _previewWindow.Height = winH;
        _previewTitleBlock.Text = title;

        // Position beside the wheel on the side of the hovered slice, clamped to work area
        double angle = _slots.Count > 0 ? (2.0 * Math.PI * slotIndex / _slots.Count) - Math.PI / 2.0 : 0;
        bool onRight = Math.Cos(angle) >= 0;
        double targetLeft = onRight ? Left + Width + 12 : Left - winW - 12;
        double targetTop = Top + (Height - winH) / 2.0 + Math.Sin(angle) * 60.0;

        var wa = SystemParameters.WorkArea;
        targetLeft = Math.Max(wa.Left + 8, Math.Min(wa.Right - winW - 8, targetLeft));
        targetTop = Math.Max(wa.Top + 8, Math.Min(wa.Bottom - winH - 8, targetTop));

        _previewWindow.Left = targetLeft;
        _previewWindow.Top = targetTop;
        _previewWindow.Show();

        var source = PresentationSource.FromVisual(_previewWindow);
        double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        var props = new DWM_THUMBNAIL_PROPERTIES
        {
            dwFlags = 0x00000001 | 0x00000004 | 0x00000008 | 0x00000010, // RECTDESTINATION | OPACITY | VISIBLE | SOURCECLIENTAREAONLY
            rcDestination = new RECT
            {
                Left = (int)Math.Round(pad * dpiX),
                Top = (int)Math.Round(pad * dpiY),
                Right = (int)Math.Round((pad + thumbW) * dpiX),
                Bottom = (int)Math.Round((pad + thumbH) * dpiY)
            },
            opacity = 255,
            fVisible = true,
            fSourceClientAreaOnly = true
        };
        DwmUpdateThumbnailProperties(thumbId, ref props);
    }

    private void EnsurePreviewWindow()
    {
        if (_previewWindow != null) return;

        _previewTitleBlock = new System.Windows.Controls.TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromArgb(240, 255, 255, 255)),
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(10, 0, 10, 8)
        };

        _previewFrame = new System.Windows.Controls.Border
        {
            Background = new SolidColorBrush(Color.FromArgb(228, 20, 20, 26)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(64, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Child = _previewTitleBlock
        };

        _previewWindow = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            Topmost = true,
            ShowInTaskbar = false,
            ShowActivated = false,
            ResizeMode = ResizeMode.NoResize,
            IsHitTestVisible = false,
            Content = _previewFrame
        };
    }

    private void UnregisterPreviewThumbnail()
    {
        if (_previewThumbId != IntPtr.Zero)
        {
            DwmUnregisterThumbnail(_previewThumbId);
            _previewThumbId = IntPtr.Zero;
        }
        _activePreviewHwnd = IntPtr.Zero;
    }

    private void HideWindowPreview()
    {
        _previewHoverTimer?.Stop();
        _pendingPreviewHwnd = IntPtr.Zero;
        _pendingPreviewIndex = -1;
        UnregisterPreviewThumbnail();
        if (_previewWindow != null && _previewWindow.IsVisible)
        {
            _previewWindow.Hide();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PSIZE
    {
        public int cx;
        public int cy;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DWM_THUMBNAIL_PROPERTIES
    {
        public int dwFlags;
        public RECT rcDestination;
        public RECT rcSource;
        public byte opacity;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fVisible;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fSourceClientAreaOnly;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmRegisterThumbnail(IntPtr hwndDestination, IntPtr hwndSource, out IntPtr phThumbnailId);

    [DllImport("dwmapi.dll")]
    private static extern int DwmUnregisterThumbnail(IntPtr hThumbnailId);

    [DllImport("dwmapi.dll")]
    private static extern int DwmUpdateThumbnailProperties(IntPtr hThumbnailId, ref DWM_THUMBNAIL_PROPERTIES ptnProperties);

    [DllImport("dwmapi.dll")]
    private static extern int DwmQueryThumbnailSourceSize(IntPtr hThumbnailId, out PSIZE pSize);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    #endregion
}

