using System;
using System.Runtime.InteropServices;

namespace Taskbar.Native;

/// <summary>
/// Manages the desktop work area via SPI_SETWORKAREA so maximized windows
/// use the full screen without leaving a dead gap from the hidden native taskbar.
/// </summary>
public sealed class AppBarManager : IDisposable
{
    private const uint SpiGetWorkArea = 0x0030;
    private const uint SpiSetWorkArea = 0x002F;
    private const uint SpifSendChange = 0x0002;

    private Rect _originalWorkArea;
    private bool _hasSavedOriginal;

    public void SetFullScreenWorkArea(int screenWidthPx, int screenHeightPx)
    {
        if (!_hasSavedOriginal)
        {
            SystemParametersInfo(SpiGetWorkArea, 0, ref _originalWorkArea, 0);
            _hasSavedOriginal = true;
        }

        var full = new Rect
        {
            left = 0,
            top = 0,
            right = screenWidthPx,
            bottom = screenHeightPx
        };
        SystemParametersInfo(SpiSetWorkArea, 0, ref full, SpifSendChange);
    }

    public void RestoreWorkArea()
    {
        if (!_hasSavedOriginal) return;
        SystemParametersInfo(SpiSetWorkArea, 0, ref _originalWorkArea, SpifSendChange);
        _hasSavedOriginal = false;
    }

    public void Dispose() => RestoreWorkArea();

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int left;
        public int top;
        public int right;
        public int bottom;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref Rect pvParam, uint fWinIni);
}
