using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Win32;
using TatchiPenRingu.Core;
using TatchiPenRingu.Native;

namespace TatchiPenRingu.Input;

public sealed class InputHookService : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly AppSettings _settings;
    private readonly StylusTriggerEngine _triggerEngine;
    private readonly HidPenMonitor _hidPenMonitor;
    private readonly DispatcherTimer _deferTimer;
    private readonly DispatcherTimer _hidHoldTimer;

    private readonly Win32.LowLevelHookProc _mouseProc;
    private readonly Win32.LowLevelHookProc _keyboardProc;
    private readonly Win32.WinEventDelegate _foregroundProc;

    private IntPtr _mouseHook;
    private IntPtr _keyboardHook;
    private IntPtr _foregroundHook;
    private bool _disposed;
    private bool _ringVisible;
    private bool _scrollZoomLocked;
    private bool _liveTesterCaptureActive;
    private IntPtr _ringOwnerHwnd;

    public event Action<int, int, IntPtr, string>? RingTriggerRequested;
    public event Action<string>? EmergencyDismissRequested;
    public event Action<IntPtr>? ForegroundWindowChanged;
    public event Action<HidPenSnapshot>? LivePenSnapshotReceived;
    public event Action<string>? LiveMouseEventReceived;

    public bool IsRingVisible
    {
        get => _ringVisible;
        set => _ringVisible = value;
    }

    public bool IsScrollZoomLocked
    {
        get => _scrollZoomLocked;
        set => _scrollZoomLocked = value;
    }

    public bool LiveTesterCaptureActive
    {
        get => _liveTesterCaptureActive;
        set => _liveTesterCaptureActive = value;
    }

    public IntPtr RingOverlayHwnd
    {
        get => _ringOwnerHwnd;
        set => _ringOwnerHwnd = value;
    }

    public StylusTriggerEngine TriggerEngine => _triggerEngine;
    public bool IsMouseHookActive => _mouseHook != IntPtr.Zero;
    public bool IsKeyboardHookActive => _keyboardHook != IntPtr.Zero;
    public bool IsHidPenActive => _hidPenMonitor.IsRegistered;

    public InputHookService(Dispatcher dispatcher, AppSettings settings)
    {
        _dispatcher = dispatcher;
        _settings = settings;
        _triggerEngine = new StylusTriggerEngine();
        ApplySettings();

        _hidPenMonitor = new HidPenMonitor();
        _hidPenMonitor.PenSnapshotReceived += OnHidPenSnapshot;

        _deferTimer = new DispatcherTimer(DispatcherPriority.Send, _dispatcher);
        _deferTimer.Tick += OnDeferTimerTick;

        _hidHoldTimer = new DispatcherTimer(DispatcherPriority.Send, _dispatcher);
        _hidHoldTimer.Tick += OnHidHoldTimerTick;

        _mouseProc = MouseHookCallback;
        _keyboardProc = KeyboardHookCallback;
        _foregroundProc = ForegroundEventCallback;
    }

    public void ApplySettings()
    {
        _triggerEngine.TriggerButton = _settings.TriggerButton;
        _triggerEngine.TriggerGesture = _settings.TriggerGesture;
        _triggerEngine.FirstButtonHidUsage = _settings.FirstButtonHidUsage == 0
            ? Win32.HID_USAGE_BARREL_SWITCH
            : _settings.FirstButtonHidUsage;
        _triggerEngine.HoverShortPressMaxMs = Math.Clamp(_settings.HoverShortPressMaxMs, 150, 900);
        _triggerEngine.HoldTriggerMs = Math.Clamp(_settings.HoldTriggerMs, 120, 700);
        _triggerEngine.DoubleTapWindowMs = Math.Clamp(_settings.DoubleTapWindowMs, 200, 600);
        _triggerEngine.SecondTapWaitMs = Math.Clamp(_settings.DoubleTapWindowMs - 70, 120, 420);
        _triggerEngine.HoverDoubleTapWindowMs = Math.Clamp(_settings.HoverHoldArmWindowMs, 280, 900);
    }

    public void Start()
    {
        _hidPenMonitor.Start();

        using var curProc = Process.GetCurrentProcess();
        using var curMod = curProc.MainModule;
        IntPtr hMod = Win32.GetModuleHandle(curMod?.ModuleName);

        _mouseHook = Win32.SetWindowsHookEx(Win32.WH_MOUSE_LL, _mouseProc, hMod, 0);
        _keyboardHook = Win32.SetWindowsHookEx(Win32.WH_KEYBOARD_LL, _keyboardProc, hMod, 0);
        _foregroundHook = Win32.SetWinEventHook(
            Win32.EVENT_SYSTEM_FOREGROUND,
            Win32.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero,
            _foregroundProc,
            0,
            0,
            Win32.WINEVENT_OUTOFCONTEXT | Win32.WINEVENT_SKIPOWNPROCESS);

        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;

        AppLogger.Info($"InputHookService started (mouseHook={IsMouseHookActive}, kbHook={IsKeyboardHookActive}, hidPen={IsHidPenActive}, fgHook={_foregroundHook != IntPtr.Zero}, button={_settings.TriggerButton}, gesture={_settings.TriggerGesture}, firstUsage=0x{_settings.FirstButtonHidUsage:X2})");
    }

    public void ResetState()
    {
        _triggerEngine.Reset();
        _dispatcher.BeginInvoke(() =>
        {
            _deferTimer.Stop();
            _hidHoldTimer.Stop();
        });
    }

    private void OnHidPenSnapshot(HidPenSnapshot snap)
    {
        LivePenSnapshotReceived?.Invoke(snap);

        if (!_settings.TriggersEnabled || _liveTesterCaptureActive)
            return;

        IntPtr fg = Win32.GetForegroundWindow();
        bool isTargetContext = IsForegroundTargetAllowed(fg);

        var decision = _triggerEngine.OnHidPenSnapshot(in snap, isTargetContext, _ringVisible);
        switch (decision.Kind)
        {
            case HidTriggerActionKind.ArmHoldTimer:
                _hidHoldTimer.Stop();
                _hidHoldTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(decision.DeferMs, 80, 800));
                _hidHoldTimer.Start();
                break;

            case HidTriggerActionKind.CancelHoldTimer:
                _hidHoldTimer.Stop();
                break;

            case HidTriggerActionKind.OpenRing:
                _hidHoldTimer.Stop();
                Win32.GetCursorPos(out var pt);
                RingTriggerRequested?.Invoke(pt.X, pt.Y, fg, decision.Reason);
                break;

            case HidTriggerActionKind.ToggleCloseRing:
                _hidHoldTimer.Stop();
                EmergencyDismissRequested?.Invoke(decision.Reason);
                break;
        }
    }

    private void OnHidHoldTimerTick(object? sender, EventArgs e)
    {
        _hidHoldTimer.Stop();
        if (!_settings.TriggersEnabled || _liveTesterCaptureActive) return;

        IntPtr fg = Win32.GetForegroundWindow();
        bool allowed = IsForegroundTargetAllowed(fg);
        var decision = _triggerEngine.OnHidHoldTimerElapsed(Environment.TickCount64, allowed, _ringVisible);
        if (decision.Kind == HidTriggerActionKind.OpenRing)
        {
            Win32.GetCursorPos(out var pt);
            RingTriggerRequested?.Invoke(pt.X, pt.Y, fg, decision.Reason);
        }
    }

    private bool IsForegroundTargetAllowed(IntPtr fg)
    {
        string? fgProc = Win32.GetProcessNameForWindow(fg);
        bool isSelf = string.Equals(fgProc, AppPaths.AppInternalName, StringComparison.OrdinalIgnoreCase);
        return !isSelf && _settings.IsProcessAllowed(fgProc);
    }

    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0)
            return Win32.CallNextHookEx(_mouseHook, nCode, wParam, lParam);

        try
        {
            var hookStruct = Marshal.PtrToStructure<Win32.MSLLHOOKSTRUCT>(lParam);
            if (Win32.IsSynthetic(hookStruct.dwExtraInfo))
                return Win32.CallNextHookEx(_mouseHook, nCode, wParam, lParam);

            int msg = wParam.ToInt32();

            if (_liveTesterCaptureActive && msg is Win32.WM_RBUTTONDOWN or Win32.WM_RBUTTONUP or Win32.WM_LBUTTONDOWN)
            {
                string src = Win32.IsPenExtraInfo(hookStruct.dwExtraInfo)
                    ? "Pen"
                    : (Win32.IsTouchExtraInfo(hookStruct.dwExtraInfo) ? "Touch" : "Mouse");
                string mName = msg switch
                {
                    Win32.WM_RBUTTONDOWN => "WM_RBUTTONDOWN",
                    Win32.WM_RBUTTONUP => "WM_RBUTTONUP",
                    _ => "WM_LBUTTONDOWN"
                };
                _dispatcher.BeginInvoke(() => LiveMouseEventReceived?.Invoke($"{src} → {mName} at ({hookStruct.pt.X},{hookStruct.pt.Y})"));
            }

            // Layer 1 Scroll/Zoom Lock failsafe
            if (_scrollZoomLocked && !_ringVisible)
            {
                bool isWheel = msg is Win32.WM_MOUSEWHEEL or Win32.WM_MOUSEHWHEEL;
                bool isTouchMouse = Win32.IsTouchExtraInfo(hookStruct.dwExtraInfo) && msg != Win32.WM_MOUSEMOVE;
                if ((isWheel || isTouchMouse) && Win32.IsXournalWindow(Win32.GetForegroundWindow()))
                {
                    return (IntPtr)1;
                }
            }

            if (!_settings.TriggersEnabled || _liveTesterCaptureActive)
                return Win32.CallNextHookEx(_mouseHook, nCode, wParam, lParam);

            if (_ringVisible)
            {
                if (msg == Win32.WM_RBUTTONDOWN)
                {
                    _dispatcher.BeginInvoke(() => EmergencyDismissRequested?.Invoke("right_click_while_open"));
                    return (IntPtr)1;
                }
                if (msg == Win32.WM_RBUTTONUP) return (IntPtr)1;
                return Win32.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
            }

            // Mouse/Stylus Double-Right-Click interception ONLY active when DoubleRightClick or MouseDoubleRightClick is enabled!
            // When using HID HoverShortPress/HoverHold/HoverDoubleTap for the stylus, single right-click passes with ZERO deferral!
            bool allowMouseDoubleClick = _settings.AllowMouseDoubleRightClick || _settings.TriggerGesture == StylusTriggerGesture.DoubleRightClick;
            if (!allowMouseDoubleClick)
                return Win32.CallNextHookEx(_mouseHook, nCode, wParam, lParam);

            long nowMs = Environment.TickCount64;

            if (msg == Win32.WM_RBUTTONDOWN)
            {
                IntPtr fg = Win32.GetForegroundWindow();
                bool isPen = Win32.IsPenExtraInfo(hookStruct.dwExtraInfo);
                bool appAllowed = IsForegroundTargetAllowed(fg);

                // If user uses HID HoverShortPress/HoverHold/HoverDoubleTap for pen, NEVER defer pen right-clicks!
                bool interceptThisRightClick = appAllowed && (
                    (_settings.TriggerGesture == StylusTriggerGesture.DoubleRightClick && (isPen || _settings.AllowMouseDoubleRightClick)) ||
                    (!isPen && _settings.AllowMouseDoubleRightClick));

                var decision = _triggerEngine.OnRightDown(hookStruct.pt.X, hookStruct.pt.Y, interceptThisRightClick, nowMs);
                return ApplyTriggerDecision(decision, fg, nCode, wParam, lParam);
            }

            if (msg == Win32.WM_RBUTTONUP)
            {
                var decision = _triggerEngine.OnRightUp(hookStruct.pt.X, hookStruct.pt.Y, nowMs);
                return ApplyTriggerDecision(decision, Win32.GetForegroundWindow(), nCode, wParam, lParam);
            }

            if (msg == Win32.WM_MOUSEMOVE && !_triggerEngine.IsIdle)
            {
                var decision = _triggerEngine.OnPointerMove(hookStruct.pt.X, hookStruct.pt.Y, nowMs);
                ApplyMoveOrTimerDecision(decision);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("MouseHookCallback exception; resetting trigger state", ex);
            _triggerEngine.Reset();
        }

        return Win32.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private IntPtr ApplyTriggerDecision(TriggerDecision decision, IntPtr fgHwnd, int nCode, IntPtr wParam, IntPtr lParam)
    {
        switch (decision.Kind)
        {
            case TriggerDecisionKind.PassThrough:
                return Win32.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
            case TriggerDecisionKind.ConsumeOnly:
                return (IntPtr)1;
            case TriggerDecisionKind.ConsumeAndDeferHold:
            case TriggerDecisionKind.ConsumeAndDeferSecondTap:
                ArmDeferTimer(decision.DeferMs);
                return (IntPtr)1;
            case TriggerDecisionKind.ConsumeAndOpenRing:
                _dispatcher.BeginInvoke(() =>
                {
                    _deferTimer.Stop();
                    RingTriggerRequested?.Invoke(decision.X, decision.Y, fgHwnd, decision.Reason);
                });
                return (IntPtr)1;
            case TriggerDecisionKind.ReplayPendingSingleRightClick:
                _dispatcher.BeginInvoke(() =>
                {
                    _deferTimer.Stop();
                    KeyboardSender.ReplaySyntheticRightClick(decision.X, decision.Y);
                });
                return Win32.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
            default:
                return Win32.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }
    }

    private void ApplyMoveOrTimerDecision(TriggerDecision decision)
    {
        if (decision.Kind == TriggerDecisionKind.FlushPendingRightDown)
        {
            _dispatcher.BeginInvoke(() =>
            {
                _deferTimer.Stop();
                KeyboardSender.ReplaySyntheticRightDown(decision.X, decision.Y);
            });
        }
        else if (decision.Kind == TriggerDecisionKind.ReplayPendingSingleRightClick)
        {
            _dispatcher.BeginInvoke(() =>
            {
                _deferTimer.Stop();
                KeyboardSender.ReplaySyntheticRightClick(decision.X, decision.Y);
            });
        }
    }

    private void ArmDeferTimer(int delayMs)
    {
        int clamped = Math.Clamp(delayMs, 40, 600);
        _dispatcher.BeginInvoke(() =>
        {
            _deferTimer.Stop();
            _deferTimer.Interval = TimeSpan.FromMilliseconds(clamped);
            _deferTimer.Start();
        });
    }

    private void OnDeferTimerTick(object? sender, EventArgs e)
    {
        _deferTimer.Stop();
        var decision = _triggerEngine.OnDeferTimerElapsed(Environment.TickCount64);
        ApplyMoveOrTimerDecision(decision);
    }

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0)
            return Win32.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);

        try
        {
            var kb = Marshal.PtrToStructure<Win32.KBDLLHOOKSTRUCT>(lParam);
            if (Win32.IsSynthetic(kb.dwExtraInfo))
                return Win32.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);

            int msg = wParam.ToInt32();
            bool isKeyDown = msg is Win32.WM_KEYDOWN or Win32.WM_SYSKEYDOWN;

            if (isKeyDown)
            {
                if (kb.vkCode == Win32.VK_ESCAPE && (_ringVisible || !_triggerEngine.IsIdle))
                {
                    _triggerEngine.Reset();
                    _dispatcher.BeginInvoke(() =>
                    {
                        _deferTimer.Stop();
                        _hidHoldTimer.Stop();
                        KeyboardSender.ReleaseAllHeldModifiers();
                        EmergencyDismissRequested?.Invoke("escape_key");
                    });
                    return (IntPtr)1;
                }

                if (_ringVisible && (kb.vkCode == Win32.VK_LWIN || kb.vkCode == Win32.VK_RWIN ||
                    (kb.vkCode == Win32.VK_TAB && (Win32.IsKeyDown(Win32.VK_LMENU) || Win32.IsKeyDown(Win32.VK_RMENU)))))
                {
                    _triggerEngine.Reset();
                    _dispatcher.BeginInvoke(() => EmergencyDismissRequested?.Invoke("task_switch_key"));
                }

                if (_settings.TriggersEnabled && _settings.EnableFallbackHotkey && kb.vkCode == Win32.VK_SPACE)
                {
                    bool ctrl = Win32.IsKeyDown(Win32.VK_LCONTROL) || Win32.IsKeyDown(Win32.VK_RCONTROL);
                    bool alt = Win32.IsKeyDown(Win32.VK_LMENU) || Win32.IsKeyDown(Win32.VK_RMENU);
                    if (ctrl && alt)
                    {
                        Win32.GetCursorPos(out var pt);
                        IntPtr fg = Win32.GetForegroundWindow();
                        _dispatcher.BeginInvoke(() =>
                        {
                            if (_ringVisible) EmergencyDismissRequested?.Invoke("hotkey_toggle_off");
                            else RingTriggerRequested?.Invoke(pt.X, pt.Y, fg, "hotkey_ctrl_alt_space");
                        });
                        return (IntPtr)1;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("KeyboardHookCallback exception", ex);
        }

        return Win32.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    private void ForegroundEventCallback(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (hwnd == _ringOwnerHwnd) return;

        _triggerEngine.Reset();
        _dispatcher.BeginInvoke(() =>
        {
            _deferTimer.Stop();
            _hidHoldTimer.Stop();
            if (_ringVisible) EmergencyDismissRequested?.Invoke("foreground_changed");
            ForegroundWindowChanged?.Invoke(hwnd);
        });
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        AppLogger.Info($"PowerModeChanged: {e.Mode}");
        _triggerEngine.Reset();
        _dispatcher.BeginInvoke(() =>
        {
            _deferTimer.Stop();
            _hidHoldTimer.Stop();
            KeyboardSender.ReleaseAllHeldModifiers();
            EmergencyDismissRequested?.Invoke($"power_{e.Mode}");
        });
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        AppLogger.Info($"SessionSwitch: {e.Reason}");
        _triggerEngine.Reset();
        _dispatcher.BeginInvoke(() =>
        {
            _deferTimer.Stop();
            _hidHoldTimer.Stop();
            KeyboardSender.ReleaseAllHeldModifiers();
            EmergencyDismissRequested?.Invoke($"session_{e.Reason}");
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { SystemEvents.PowerModeChanged -= OnPowerModeChanged; } catch { }
        try { SystemEvents.SessionSwitch -= OnSessionSwitch; } catch { }
        try { _deferTimer.Stop(); _hidHoldTimer.Stop(); } catch { }

        if (_mouseHook != IntPtr.Zero) { Win32.UnhookWindowsHookEx(_mouseHook); _mouseHook = IntPtr.Zero; }
        if (_keyboardHook != IntPtr.Zero) { Win32.UnhookWindowsHookEx(_keyboardHook); _keyboardHook = IntPtr.Zero; }
        if (_foregroundHook != IntPtr.Zero) { Win32.UnhookWinEvent(_foregroundHook); _foregroundHook = IntPtr.Zero; }

        _hidPenMonitor.Dispose();
        KeyboardSender.ReleaseAllHeldModifiers();
        AppLogger.Info("InputHookService cleanly unhooked and disposed.");
    }
}
