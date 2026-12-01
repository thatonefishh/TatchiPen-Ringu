namespace TatchiPenRingu.Input;

public enum TriggerDecisionKind
{
    PassThrough,
    ConsumeOnly,
    ConsumeAndDeferHold,
    ConsumeAndDeferSecondTap,
    ConsumeAndOpenRing,
    FlushPendingRightDown,
    ReplayPendingSingleRightClick
}

public readonly record struct TriggerDecision(
    TriggerDecisionKind Kind,
    int X = 0,
    int Y = 0,
    int DeferMs = 0,
    string Reason = "");

/// <summary>
/// Pure, deterministic, event-driven state machine for TatchiPen Ringu's stylus barrel-button triggers.
/// Supports:
///  1. Hover double-tap-and-hold Upper barrel button + screen tip touch (via HID Raw Input; 0ms delay on single right-click).
///  2. Quick double-tap Right-click (smart deferral that preserves single right-click, right-drag, and right-hold).
/// </summary>
public sealed class StylusTriggerEngine
{
    private enum RightButtonState
    {
        Idle,
        HoldingFirstDown,
        WaitingSecondDown,
        SuppressingTriggerUp
    }

    private readonly object _lock = new();

    public int HoldFlushMs { get; set; } = 210;
    public int SecondTapWaitMs { get; set; } = 240;
    public int DoubleTapWindowMs { get; set; } = 360;
    public int HoverDoubleTapWindowMs { get; set; } = 500;
    public int HoverArmExpiryMs { get; set; } = 1500;
    public int DragThresholdPx { get; set; } = 12;
    public int DoubleTapRadiusPx { get; set; } = 34;
    public int PostOpenDebounceMs { get; set; } = 220;

    private RightButtonState _state = RightButtonState.Idle;
    private int _firstX;
    private int _firstY;
    private long _firstDownMs;
    private long _firstUpMs;
    private long _lastTriggerOpenMs = -10_000;

    private bool _prevBarrelDown;
    private int _hoverBarrelTaps;
    private bool _sawReleaseAfterFirstTap;
    private long _hoverFirstRiseMs;
    private long _hoverArmedAtMs;
    private long _hoverBarrelReleaseGraceUntilMs;
    private bool _isHoverArmed;

    public bool IsHoverArmed
    {
        get { lock (_lock) return _isHoverArmed; }
    }

    public bool IsIdle
    {
        get { lock (_lock) return _state == RightButtonState.Idle; }
    }

    public void OnHidPenReport(bool inRange, bool tipDown, bool barrelDown, long nowMs)
    {
        lock (_lock)
        {
            if (!inRange)
            {
                ResetHoverLocked();
                _prevBarrelDown = false;
                return;
            }

            bool barrelRose = barrelDown && !_prevBarrelDown;
            bool barrelFell = !barrelDown && _prevBarrelDown;

            if (!tipDown)
            {
                if (barrelRose)
                {
                    if (_hoverBarrelTaps == 1 && _sawReleaseAfterFirstTap && (nowMs - _hoverFirstRiseMs) <= HoverDoubleTapWindowMs)
                    {
                        _hoverBarrelTaps = 2;
                        _isHoverArmed = true;
                        _hoverArmedAtMs = nowMs;
                        _hoverBarrelReleaseGraceUntilMs = 0;
                    }
                    else
                    {
                        _hoverBarrelTaps = 1;
                        _sawReleaseAfterFirstTap = false;
                        _hoverFirstRiseMs = nowMs;
                        _isHoverArmed = false;
                    }
                }
                else if (barrelFell)
                {
                    if (_hoverBarrelTaps == 1)
                    {
                        _sawReleaseAfterFirstTap = true;
                    }
                    else if (_isHoverArmed)
                    {
                        _hoverBarrelReleaseGraceUntilMs = nowMs + 180;
                    }
                }

                if (_isHoverArmed)
                {
                    if ((nowMs - _hoverArmedAtMs) > HoverArmExpiryMs ||
                        (_hoverBarrelReleaseGraceUntilMs > 0 && nowMs > _hoverBarrelReleaseGraceUntilMs))
                    {
                        ResetHoverLocked();
                    }
                }
            }

            _prevBarrelDown = barrelDown;
        }
    }

    public TriggerDecision OnRightDown(int x, int y, bool isTargetContext, long nowMs)
    {
        lock (_lock)
        {
            if ((nowMs - _lastTriggerOpenMs) < PostOpenDebounceMs)
            {
                _state = RightButtonState.SuppressingTriggerUp;
                return new TriggerDecision(TriggerDecisionKind.ConsumeOnly, x, y, 0, "post_open_debounce");
            }

            if (isTargetContext && IsHoverArmedValidLocked(nowMs))
            {
                ResetHoverLocked();
                _state = RightButtonState.SuppressingTriggerUp;
                _lastTriggerOpenMs = nowMs;
                return new TriggerDecision(TriggerDecisionKind.ConsumeAndOpenRing, x, y, 0, "hover_double_tap_hold");
            }

            if (!isTargetContext)
            {
                if (_state == RightButtonState.WaitingSecondDown)
                {
                    int fx = _firstX, fy = _firstY;
                    _state = RightButtonState.Idle;
                    return new TriggerDecision(TriggerDecisionKind.ReplayPendingSingleRightClick, fx, fy, 0, "context_lost_flush");
                }
                return new TriggerDecision(TriggerDecisionKind.PassThrough, x, y);
            }

            if (_state == RightButtonState.Idle)
            {
                _firstX = x;
                _firstY = y;
                _firstDownMs = nowMs;
                _state = RightButtonState.HoldingFirstDown;
                return new TriggerDecision(TriggerDecisionKind.ConsumeAndDeferHold, x, y, HoldFlushMs, "first_down_deferred");
            }

            if (_state == RightButtonState.WaitingSecondDown)
            {
                bool withinTime = (nowMs - _firstDownMs) <= DoubleTapWindowMs;
                bool withinDist = DistanceSquared(x, y, _firstX, _firstY) <= (DoubleTapRadiusPx * DoubleTapRadiusPx);

                if (withinTime && withinDist)
                {
                    _state = RightButtonState.SuppressingTriggerUp;
                    _lastTriggerOpenMs = nowMs;
                    ResetHoverLocked();
                    return new TriggerDecision(TriggerDecisionKind.ConsumeAndOpenRing, x, y, 0, "quick_double_right_tap");
                }

                int fx = _firstX, fy = _firstY;
                _state = RightButtonState.Idle;
                return new TriggerDecision(TriggerDecisionKind.ReplayPendingSingleRightClick, fx, fy, 0, "second_tap_missed");
            }

            if (_state == RightButtonState.SuppressingTriggerUp)
            {
                return new TriggerDecision(TriggerDecisionKind.ConsumeOnly, x, y, 0, "suppressing_extra_down");
            }

            return new TriggerDecision(TriggerDecisionKind.PassThrough, x, y);
        }
    }

    public TriggerDecision OnRightUp(int x, int y, long nowMs)
    {
        lock (_lock)
        {
            if (_state == RightButtonState.SuppressingTriggerUp)
            {
                _state = RightButtonState.Idle;
                return new TriggerDecision(TriggerDecisionKind.ConsumeOnly, x, y, 0, "suppress_trigger_up");
            }

            if (_state == RightButtonState.HoldingFirstDown)
            {
                _firstUpMs = nowMs;
                _state = RightButtonState.WaitingSecondDown;
                int remaining = Math.Clamp(SecondTapWaitMs, 80, DoubleTapWindowMs);
                return new TriggerDecision(TriggerDecisionKind.ConsumeAndDeferSecondTap, _firstX, _firstY, remaining, "await_second_tap");
            }

            return new TriggerDecision(TriggerDecisionKind.PassThrough, x, y);
        }
    }

    public TriggerDecision OnPointerMove(int x, int y, long nowMs)
    {
        lock (_lock)
        {
            if (_state == RightButtonState.HoldingFirstDown)
            {
                if (DistanceSquared(x, y, _firstX, _firstY) > (DragThresholdPx * DragThresholdPx))
                {
                    int fx = _firstX, fy = _firstY;
                    _state = RightButtonState.Idle;
                    return new TriggerDecision(TriggerDecisionKind.FlushPendingRightDown, fx, fy, 0, "right_drag_detected");
                }
            }
            else if (_state == RightButtonState.WaitingSecondDown)
            {
                if (DistanceSquared(x, y, _firstX, _firstY) > (DoubleTapRadiusPx * DoubleTapRadiusPx))
                {
                    int fx = _firstX, fy = _firstY;
                    _state = RightButtonState.Idle;
                    return new TriggerDecision(TriggerDecisionKind.ReplayPendingSingleRightClick, fx, fy, 0, "moved_away_single_click");
                }
            }

            return new TriggerDecision(TriggerDecisionKind.PassThrough, x, y);
        }
    }

    public TriggerDecision OnDeferTimerElapsed(long nowMs)
    {
        lock (_lock)
        {
            if (_state == RightButtonState.HoldingFirstDown && (nowMs - _firstDownMs) >= HoldFlushMs)
            {
                int fx = _firstX, fy = _firstY;
                _state = RightButtonState.Idle;
                return new TriggerDecision(TriggerDecisionKind.FlushPendingRightDown, fx, fy, 0, "hold_timeout_flush");
            }

            if (_state == RightButtonState.WaitingSecondDown && (nowMs - _firstUpMs) >= SecondTapWaitMs)
            {
                int fx = _firstX, fy = _firstY;
                _state = RightButtonState.Idle;
                return new TriggerDecision(TriggerDecisionKind.ReplayPendingSingleRightClick, fx, fy, 0, "single_click_timeout_replay");
            }

            return new TriggerDecision(TriggerDecisionKind.PassThrough);
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _state = RightButtonState.Idle;
            ResetHoverLocked();
        }
    }

    private bool IsHoverArmedValidLocked(long nowMs)
    {
        if (!_isHoverArmed) return false;
        if ((nowMs - _hoverArmedAtMs) > HoverArmExpiryMs)
        {
            ResetHoverLocked();
            return false;
        }
        if (_hoverBarrelReleaseGraceUntilMs > 0 && nowMs > _hoverBarrelReleaseGraceUntilMs)
        {
            ResetHoverLocked();
            return false;
        }
        return true;
    }

    private void ResetHoverLocked()
    {
        _hoverBarrelTaps = 0;
        _sawReleaseAfterFirstTap = false;
        _isHoverArmed = false;
        _hoverArmedAtMs = 0;
        _hoverBarrelReleaseGraceUntilMs = 0;
    }

    private static int DistanceSquared(int x1, int y1, int x2, int y2)
    {
        int dx = x1 - x2;
        int dy = y1 - y2;
        return dx * dx + dy * dy;
    }
}
