using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Taskbar.Services;

namespace Taskbar.Native;

/// <summary>
/// Global low-level keyboard hook for Tab hold-vs-tap:
/// - Quick tap (&lt; 200ms) injects a normal Tab keypress.
/// - Hold (&gt;= 200ms) fires OnHoldStart / OnHoldEnd for the radial wheel.
/// - Alt+Tab, Ctrl+Tab, Shift+Tab, Win+Tab pass through untouched.
/// </summary>
public sealed class KeyboardHook : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WmKeydown = 0x0100;
    private const int WmKeyup = 0x0101;
    private const int WmSyskeydown = 0x0104;
    private const int WmSyskeyup = 0x0105;
    private const int VkLWin = 0x5B;
    private const int VkRWin = 0x5C;
    private const int VkControl = 0x11;
    public const uint InjectedTag = 0x54414200;

    private readonly LowLevelKeyboardProc _proc;
    private readonly DispatcherTimer _holdTimer;
    private IntPtr _hookId;
    private bool _tabDown;
    private bool _holdTriggered;
    private bool _winDown;
    private bool _winComboUsed;
    private byte _winVk;
    private bool _ctrlSpaceDown;

    public event Action? OnHoldStart;
    public event Action? OnHoldEnd;
    public event Action? OnWinTap;
    public event Action? OnAltSpace;
    public event Action? OnMediaOrVolumeKey;

    public KeyboardHook()
    {
        _proc = HookCallback;
        _holdTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ConfigService.Current.WheelHoldDelayMs) };
        ConfigService.ConfigChanged += cfg =>
        {
            _holdTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(cfg.WheelHoldDelayMs, 50, 1000));
        };
        _holdTimer.Tick += (_, _) =>
        {
            _holdTimer.Stop();
            if (_tabDown && !_holdTriggered)
            {
                _holdTriggered = true;
                OnHoldStart?.Invoke();
            }
        };
    }

    public void Start()
    {
        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule!;
        _hookId = SetWindowsHookEx(WhKeyboardLl, _proc, GetModuleHandle(curModule.ModuleName), 0);
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var info = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
            int msg = wParam.ToInt32();

            // Hardware Volume keys -> handle ourselves so native Windows Volume OSD never pops up
            if (info.vkCode is 0xAD or 0xAE or 0xAF)
            {
                if (msg == WmKeydown || msg == WmSyskeydown)
                {
                    uint vk = info.vkCode;
                    Dispatcher.CurrentDispatcher.BeginInvoke(() =>
                    {
                        if (vk == 0xAD) Taskbar.Services.VolumeService.ToggleMute();
                        else if (vk == 0xAE) Taskbar.Services.VolumeService.AdjustVolume(-0.02f);
                        else if (vk == 0xAF) Taskbar.Services.VolumeService.AdjustVolume(0.02f);
                        OnMediaOrVolumeKey?.Invoke();
                    });
                }
                return (IntPtr)1;
            }

            // Hardware Media keys -> trigger OSD HUD
            if (msg == WmKeydown && info.vkCode is 0xB0 or 0xB1 or 0xB3)
            {
                Dispatcher.CurrentDispatcher.BeginInvoke(() => OnMediaOrVolumeKey?.Invoke());
            }

            // LWin/RWin solo tap -> swallow KeyDown & KeyUp so Start Menu never triggers;
            // if another key is pressed while Win is held, replay Win down so Win+E/D/R combos still work.
            if ((info.vkCode == VkLWin || info.vkCode == VkRWin) && (uint)info.dwExtraInfo != InjectedTag)
            {
                if ((msg == WmKeydown || msg == WmSyskeydown))
                {
                    if (!_winDown)
                    {
                        _winDown = true;
                        _winComboUsed = false;
                        _winVk = (byte)info.vkCode;
                    }
                    return (IntPtr)1;
                }
                if ((msg == WmKeyup || msg == WmSyskeyup) && _winDown)
                {
                    _winDown = false;
                    if (_winComboUsed)
                    {
                        keybd_event(_winVk, 0, 0x0002 /* KEYEVENTF_KEYUP */, (UIntPtr)InjectedTag);
                    }
                    else
                    {
                        Dispatcher.CurrentDispatcher.BeginInvoke(() => OnWinTap?.Invoke());
                    }
                    return (IntPtr)1;
                }
            }
            else if (_winDown && (msg == WmKeydown || msg == WmSyskeydown) && (uint)info.dwExtraInfo != InjectedTag)
            {
                if (!_winComboUsed)
                {
                    _winComboUsed = true;
                    keybd_event(_winVk, 0, 0, (UIntPtr)InjectedTag);
                }
            }

            // Ctrl + Space -> custom Launcher (avoids Windows Alt+Space system menu)
            if (info.vkCode == 0x20 /* VK_SPACE */ && (uint)info.dwExtraInfo != InjectedTag)
            {
                bool ctrlOnly = (GetAsyncKeyState(0x11) & 0x8000) != 0
                             && (GetAsyncKeyState(0x12) & 0x8000) == 0
                             && (GetAsyncKeyState(0x10) & 0x8000) == 0
                             && (GetAsyncKeyState(VkLWin) & 0x8000) == 0
                             && (GetAsyncKeyState(VkRWin) & 0x8000) == 0;

                if (msg == WmKeydown && ctrlOnly)
                {
                    if (!_ctrlSpaceDown)
                    {
                        _ctrlSpaceDown = true;
                        Dispatcher.CurrentDispatcher.BeginInvoke(() => OnAltSpace?.Invoke());
                    }
                    return (IntPtr)1;
                }
                if ((msg == WmKeyup || msg == WmSyskeyup) && _ctrlSpaceDown)
                {
                    _ctrlSpaceDown = false;
                    return (IntPtr)1;
                }
            }

            if (info.vkCode == ConfigService.Current.WheelTriggerVk && (uint)info.dwExtraInfo != InjectedTag)
            {
                if ((msg == WmKeyup || msg == WmSyskeyup) && _tabDown)
                {
                    _tabDown = false;
                    _holdTimer.Stop();
                    if (_holdTriggered)
                    {
                        _holdTriggered = false;
                        OnHoldEnd?.Invoke();
                    }
                    else
                    {
                        SendTabTap();
                    }
                    return (IntPtr)1;
                }

                bool modifiersHeld =
                    (GetAsyncKeyState(0x12) & 0x8000) != 0 || // Alt
                    (GetAsyncKeyState(0x11) & 0x8000) != 0 || // Ctrl
                    (GetAsyncKeyState(0x10) & 0x8000) != 0 || // Shift
                    (GetAsyncKeyState(VkLWin) & 0x8000) != 0 ||
                    (GetAsyncKeyState(VkRWin) & 0x8000) != 0;

                if (!modifiersHeld && msg == WmKeydown)
                {
                    if (!_tabDown)
                    {
                        _tabDown = true;
                        _holdTriggered = false;
                        _holdTimer.Start();
                    }
                    return (IntPtr)1; // Swallow until we know if tap or hold
                }
            }
        }
        return CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    private static void SendTabTap()
    {
        byte vk = (byte)ConfigService.Current.WheelTriggerVk;
        keybd_event(vk, 0, 0, (UIntPtr)InjectedTag);
        keybd_event(vk, 0, 0x0002 /* KEYEVENTF_KEYUP */, (UIntPtr)InjectedTag);
    }

    public void Dispose()
    {
        _holdTimer.Stop();
        if (_hookId != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookId);
            _hookId = IntPtr.Zero;
        }
    }

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string lpModuleName);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
}

