using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Taskbar.Native;

/// <summary>
/// Enables native Windows Acrylic blur-behind on a transparent WPF window.
/// </summary>
public static class WindowBlur
{
    public static void EnableAcrylic(Window window, uint tintColorAbgr = 0x99101012)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        var source = System.Windows.PresentationSource.FromVisual(window);
        double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
        int w = (int)Math.Ceiling(window.ActualWidth * dpiX);
        int h = (int)Math.Ceiling(window.ActualHeight * dpiY);
        if (w > 0 && h > 0)
        {
            var rgn = CreateRoundRectRgn(0, 0, w + 1, h + 1, h, h);
            SetWindowRgn(hwnd, rgn, true);
        }

        // Disable DWM's rectangular non-client shadow/border around the rounded region
        int ncrpDisabled = 1; // DWMNCRP_DISABLED
        DwmSetWindowAttribute(hwnd, 2 /* DWMWA_NCRENDERING_POLICY */, ref ncrpDisabled, sizeof(int));

        var accent = new AccentPolicy
        {
            AccentState = AccentState.AccentEnableBlurBehind,
            AccentFlags = 2,
            GradientColor = tintColorAbgr
        };

        var size = Marshal.SizeOf(accent);
        var ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, ptr, false);
            var data = new WindowCompositionAttributeData
            {
                Attribute = WindowCompositionAttribute.WcaAccentPolicy,
                SizeOfData = size,
                Data = ptr
            };
            SetWindowCompositionAttribute(hwnd, ref data);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private enum AccentState
    {
        AccentDisabled = 0,
        AccentEnableBlurBehind = 3,
        AccentEnableAcrylicBlurBehind = 4
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public AccentState AccentState;
        public int AccentFlags;
        public uint GradientColor;
        public int AnimationId;
    }

    private enum WindowCompositionAttribute
    {
        WcaAccentPolicy = 19
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData
    {
        public WindowCompositionAttribute Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(int nLeftRect, int nTopRect, int nRightRect, int nBottomRect, int nWidthEllipse, int nHeightEllipse);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}

