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
        ImageSource? Icon);

    private readonly List<WheelSlot> _slots = new();
    private readonly List<System.Windows.Shapes.Path> _wedgePaths = new();
    private int _selectedIndex = -1;
    private int _dragIndex = -1;

    public WheelWindow()
    {
        InitializeComponent();
        MouseMove += OnMouseMove;
        MouseDown += OnMouseDown;
        MouseLeftButtonUp += OnMouseLeftButtonUp;
    }

    public void OpenWheel()
    {
        Left = (SystemParameters.PrimaryScreenWidth - Width) / 2.0;
        Top = (SystemParameters.PrimaryScreenHeight - Height) / 2.0;
        _selectedIndex = -1;
        BuildSlots();
        RenderWheel();
        Show();
        Activate();
        UpdateSelectionFromCursor();

        var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(140);
        WheelRoot.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, dur) { EasingFunction = ease });
        WheelScale.BeginAnimation(ScaleTransform.ScaleXProperty, new System.Windows.Media.Animation.DoubleAnimation(0.88, 1.0, dur) { EasingFunction = ease });
        WheelScale.BeginAnimation(ScaleTransform.ScaleYProperty, new System.Windows.Media.Animation.DoubleAnimation(0.88, 1.0, dur) { EasingFunction = ease });
    }

    public void CloseAndActivate()
    {
        if (!IsVisible) return;
        UpdateSelectionFromCursor();

        if (_selectedIndex >= 0 && _selectedIndex < _slots.Count)
        {
            var slot = _slots[_selectedIndex];
            if (slot.Label == "Desktop" && slot.Pinned == null && slot.Hwnd == IntPtr.Zero)
            {
                Hide();
                // Win + D minimizes all windows to show Desktop
                keybd_event(0x5B, 0, 0, UIntPtr.Zero);
                keybd_event(0x44, 0, 0, UIntPtr.Zero);
                keybd_event(0x44, 0, 0x0002, UIntPtr.Zero);
                keybd_event(0x5B, 0, 0x0002, UIntPtr.Zero);
                return;
            }
            else if (slot.Pinned != null)
            {
                if (slot.Hwnd == IntPtr.Zero) Hide();
                PinnedAppsService.LaunchOrFocus(slot.Pinned, slot.Hwnd);
            }
            else if (slot.Hwnd != IntPtr.Zero)
            {
                PinnedAppsService.LaunchOrFocus(new PinnedApp { Label = slot.Label }, slot.Hwnd);
            }
        }

        Hide();
    }

    private void BuildSlots()
    {
        _slots.Clear();
        var pinned = PinnedAppsService.Load();
        var openWindows = EnumerateOpenWindows();

        // Add pinned apps first (matching any open window by exe name)
        var matchedHwnds = new HashSet<IntPtr>();
        foreach (var app in pinned)
        {
            if (_slots.Count >= 12) break;
            string exeName = System.IO.Path.GetFileNameWithoutExtension(app.ExePath);
            IntPtr foundHwnd = IntPtr.Zero;
            int foundPid = 0;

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

            _slots.Add(new WheelSlot(app.Label, app, foundHwnd, foundPid, PinnedAppsService.GetIcon(app.ExePath)));
        }

        // Add remaining open unpinned windows up to 12 total (deduplicate by title so UWP/WebView2 apps don't double up)
        var seenLabels = new HashSet<string>(_slots.Select(s => s.Label), StringComparer.OrdinalIgnoreCase);
        foreach (var ow in openWindows)
        {
            if (_slots.Count >= 12) break;
            if (matchedHwnds.Contains(ow.hwnd)) continue;
            if (!seenLabels.Add(ow.title)) continue;
            if (_slots.Any(s => s.Label.Contains(ow.title, StringComparison.OrdinalIgnoreCase) ||
                                ow.title.Contains(s.Label, StringComparison.OrdinalIgnoreCase)))
                continue;

            _slots.Add(new WheelSlot(ow.title, null, ow.hwnd, ow.pid, PinnedAppsService.GetIcon(ow.exePath)));
        }

        // Always include Show Desktop at top center (index 0 = -90 deg)
        _slots.Insert(0, new WheelSlot("Desktop", null, IntPtr.Zero, 0, null));
    }

    private void RenderWheel()
    {
        WheelCanvas.Children.Clear();
        _wedgePaths.Clear();
        CenterLabel.Text = _slots.Count == 0 ? "Empty" : "Apps";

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
                IsHitTestVisible = false
            };

            if (slot.Icon != null)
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
                Text = shortLabel,
                Foreground = new SolidColorBrush(Color.FromArgb(240, 255, 255, 255)),
                FontSize = 10.5,
                FontWeight = FontWeights.Medium,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 3, 0, 0)
            });

            if (slot.Hwnd != IntPtr.Zero)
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
                Color.FromArgb(185, 70, 145, 225),
                Color.FromArgb(150, 35, 85, 145),
                new Point(0, 0),
                new Point(1, 1));
        }

        return new LinearGradientBrush(
            Color.FromArgb(140, 36, 40, 50),
            Color.FromArgb(110, 18, 20, 26),
            new Point(0, 0),
            new Point(1, 1));
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        UpdateSelectionFromPoint(e.GetPosition(this));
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
            _selectedIndex = newIndex;
            for (int i = 0; i < _wedgePaths.Count; i++)
            {
                _wedgePaths[i].Fill = CreateWedgeBrush(i == _selectedIndex);
            }
            CenterLabel.Text = _selectedIndex >= 0 ? _slots[_selectedIndex].Label : "Apps";
        }
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_selectedIndex < 0 || _selectedIndex >= _slots.Count) return;
        var slot = _slots[_selectedIndex];

        if (e.ChangedButton == MouseButton.Left && slot.Pinned != null)
        {
            _dragIndex = _selectedIndex;
            CaptureMouse();
            CenterLabel.Text = $"Move {slot.Label}...";
        }
        else if (e.ChangedButton == MouseButton.Middle && slot.Hwnd != IntPtr.Zero)
        {
            PostMessage(slot.Hwnd, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
            BuildSlots();
            RenderWheel();
        }
        else if (e.ChangedButton == MouseButton.Right)
        {
            if (slot.Pinned != null)
            {
                var list = PinnedAppsService.Load();
                list.RemoveAll(p => p.Label == slot.Pinned.Label && p.ExePath == slot.Pinned.ExePath);
                PinnedAppsService.Save(list);
                BuildSlots();
                RenderWheel();
                CenterLabel.Text = "Unpinned!";
            }
            else if (slot.Pid > 0)
            {
                try
                {
                    using var proc = Process.GetProcessById(slot.Pid);
                    string exe = proc.MainModule?.FileName ?? "";
                    if (!string.IsNullOrEmpty(exe))
                    {
                        string cmd = PinnedAppsService.GetProcessCommandLine(slot.Pid);
                        string args = "";
                        if (!string.IsNullOrEmpty(cmd))
                        {
                            int idx = cmd.IndexOf(exe, StringComparison.OrdinalIgnoreCase);
                            if (idx >= 0)
                            {
                                args = cmd[(idx + exe.Length)..].TrimStart(' ', '"');
                            }
                        }

                        var label = System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(proc.ProcessName.ToLower());
                        var list = PinnedAppsService.Load();
                        list.Add(new PinnedApp
                        {
                            Label = label,
                            ExePath = exe,
                            Args = args
                        });
                        PinnedAppsService.Save(list);
                        BuildSlots();
                        RenderWheel();
                        CenterLabel.Text = "Pinned!";
                    }
                }
                catch
                {
                    // Ignore inaccessible process
                }
            }
        }
    }

    private void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragIndex < 0) return;
        int from = _dragIndex;
        int to = _selectedIndex;
        _dragIndex = -1;
        ReleaseMouseCapture();

        if (to >= 0 && to != from && from < _slots.Count && to < _slots.Count &&
            _slots[from].Pinned != null && _slots[to].Pinned != null)
        {
            var list = PinnedAppsService.Load();
            int idxFrom = list.FindIndex(p => p.Label == _slots[from].Pinned!.Label && p.ExePath == _slots[from].Pinned!.ExePath);
            int idxTo = list.FindIndex(p => p.Label == _slots[to].Pinned!.Label && p.ExePath == _slots[to].Pinned!.ExePath);
            if (idxFrom >= 0 && idxTo >= 0)
            {
                (list[idxFrom], list[idxTo]) = (list[idxTo], list[idxFrom]);
                PinnedAppsService.Save(list);
                BuildSlots();
                RenderWheel();
                CenterLabel.Text = "Swapped!";
            }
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
            if (pid == 0) return true;

            try
            {
                using var proc = Process.GetProcessById((int)pid);
                string exe = proc.MainModule?.FileName ?? "";
                // Skip ApplicationFrameHost wrapper if a pinned UWP app already covers it
                if (proc.ProcessName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
                    return true;
                result.Add((hwnd, (int)pid, proc.ProcessName, exe, title));
            }
            catch
            {
                // Ignore protected processes
            }
            return true;
        }, IntPtr.Zero);

        return result;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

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
}

