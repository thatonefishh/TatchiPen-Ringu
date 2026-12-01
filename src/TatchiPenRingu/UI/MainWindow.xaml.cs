using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using TatchiPenRingu.Core;
using TatchiPenRingu.Input;
using TatchiPenRingu.Models;
using TatchiPenRingu.Native;
using TatchiPenRingu.Services;

namespace TatchiPenRingu.UI;

public partial class MainWindow : Window
{
    private readonly AppSettings _settings;
    private readonly InputHookService _inputHook;
    private readonly XournalBridgeService _bridge;
    private readonly ScrollZoomLockService _scrollLock;
    private readonly TouchKeyboardService _keyboard;
    private readonly AutoUpdateService _updater;

    private List<RingMainItem> _workingLayout;
    private HwndSource? _hwndSource;
    private bool _suppressUiEvents = true;
    private bool _allowRealClose;
    private bool _capturingMainShortcut;
    private bool _capturingSubShortcut;
    private bool _autoDetectingFirstButton;
    private int _lastLoggedHidMask = -1;
    private uint _lastLoggedPenFlags = uint.MaxValue;
    private UpdateCheckResult? _latestUpdateCheck;
    private int _triggerCount;

    private static readonly SolidColorBrush PillIdleBg = new(Color.FromRgb(14, 19, 28));
    private static readonly SolidColorBrush PillIdleBorder = new(Color.FromRgb(37, 49, 69));
    private static readonly SolidColorBrush PillIdleFg = new(Color.FromRgb(139, 155, 180));

    private static readonly SolidColorBrush PillActiveBg = new(Color.FromRgb(16, 52, 54));
    private static readonly SolidColorBrush PillActiveBorder = new(Color.FromRgb(0, 200, 168));
    private static readonly SolidColorBrush PillActiveFg = new(Color.FromRgb(94, 234, 212));

    private static readonly SolidColorBrush PillWarnBg = new(Color.FromRgb(56, 36, 18));
    private static readonly SolidColorBrush PillWarnBorder = new(Color.FromRgb(245, 158, 11));
    private static readonly SolidColorBrush PillWarnFg = new(Color.FromRgb(253, 230, 138));

    public event Action? TestRingRequested;
    public event Action? SettingsChanged;
    public event Action<List<RingMainItem>>? LayoutSaved;

    public MainWindow(
        AppSettings settings,
        List<RingMainItem> currentLayout,
        InputHookService inputHook,
        XournalBridgeService bridge,
        ScrollZoomLockService scrollLock,
        TouchKeyboardService keyboard,
        AutoUpdateService updater)
    {
        _suppressUiEvents = true;
        _settings = settings;
        _workingLayout = currentLayout.Select(i => i.Clone()).ToList();
        _inputHook = inputHook;
        _bridge = bridge;
        _scrollLock = scrollLock;
        _keyboard = keyboard;
        _updater = updater;

        InitializeComponent();
        LoadWindowBrandingIcon();

        VersionBadge.Text = $"v{AppPaths.CurrentVersion}";
        UpdateVersionLine.Text = $"Installed Version: v{AppPaths.CurrentVersion}  •  {AppPaths.AiAttributionText}";

        InitializeEditorDropdowns();
        RefreshRunningApps();
        RefreshAllUi();
        PopulateMainSlicesList(selectIndex: 0);
        _suppressUiEvents = false;

        PreviewKeyDown += OnWindowPreviewKeyDown;
        SourceInitialized += OnSourceInitialized;
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) StopLiveTesterCapture();
        };

        _inputHook.LivePenSnapshotReceived += OnLiveHidPenSnapshot;
        _inputHook.LiveMouseEventReceived += OnLiveMouseEvent;
    }

    public void AllowClose() => _allowRealClose = true;

    private void LoadWindowBrandingIcon()
    {
        try
        {
            using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("TatchiPenRingu.Resources.TatchiPenRingu.png");
            if (stream is null) return;

            var bmp = new System.Windows.Media.Imaging.BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bmp.StreamSource = stream;
            bmp.EndInit();
            bmp.Freeze();

            Icon = bmp;
            HeaderAppIcon.Source = bmp;
        }
        catch { }
    }

    public void SelectTab(int index)
    {
        if (index >= 0 && index < MainTabs.Items.Count)
            MainTabs.SelectedIndex = index;
    }

    public void RecordTrigger()
    {
        _triggerCount++;
        Dispatcher.BeginInvoke(RefreshOverviewStatus);
    }

    public void SetSetupSummary(XournalSetupResult result)
    {
        Dispatcher.BeginInvoke(() =>
        {
            var backupInfo = string.IsNullOrWhiteSpace(result.BackupPath)
                ? "Existing backup safe."
                : $"Latest backup: {result.BackupPath}";
            XournalBackupText.Text = $"{result.Message}\n{backupInfo}";
        });
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg is Win32.WM_POINTERENTER or Win32.WM_POINTERUPDATE or Win32.WM_POINTERDOWN or Win32.WM_POINTERUP or Win32.WM_POINTERLEAVE)
        {
            if (IsVisible && MainTabs.SelectedIndex == 1)
            {
                InspectPointerMessage(msg, wParam);
            }
        }
        return IntPtr.Zero;
    }

    private void InspectPointerMessage(int msg, IntPtr wParam)
    {
        try
        {
            uint pointerId = Win32.GetPointerIdFromWParam(wParam);
            if (!Win32.GetPointerType(pointerId, out int pointerType))
                return;

            string msgName = msg switch
            {
                Win32.WM_POINTERENTER => "ENTER",
                Win32.WM_POINTERDOWN => "DOWN",
                Win32.WM_POINTERUP => "UP",
                Win32.WM_POINTERLEAVE => "LEAVE",
                _ => "HOVER/MOVE"
            };

            if (pointerType == Win32.PT_PEN && Win32.GetPointerPenInfo(pointerId, out var penInfo))
            {
                var flags = new List<string>();
                if ((penInfo.penFlags & Win32.PEN_FLAG_BARREL) != 0) flags.Add("BARREL");
                if ((penInfo.penFlags & Win32.PEN_FLAG_ERASER) != 0) flags.Add("ERASER");
                if ((penInfo.penFlags & Win32.PEN_FLAG_INVERTED) != 0) flags.Add("INVERTED");
                string flagText = flags.Count > 0 ? string.Join(" + ", flags) : "NONE";

                LblPointerPenInfo.Text =
                    $"WM_POINTER ({msgName}) • Type: PEN  |  Flags: {flagText}  |  Pressure: {penInfo.pressure}/1024  |  Tilt: ({penInfo.tiltX}°, {penInfo.tiltY}°)";
                LblPointerPenInfo.Foreground = flags.Count > 0 ? PillActiveFg : new SolidColorBrush(Color.FromRgb(226, 232, 240));

                if (msg is Win32.WM_POINTERDOWN or Win32.WM_POINTERUP || penInfo.penFlags != _lastLoggedPenFlags)
                {
                    _lastLoggedPenFlags = penInfo.penFlags;
                    AppendTesterLog($"[WM_POINTER {msgName}] PEN flags={flagText} pressure={penInfo.pressure} tilt=({penInfo.tiltX},{penInfo.tiltY})");
                }
            }
            else if (msg is Win32.WM_POINTERDOWN or Win32.WM_POINTERUP)
            {
                string typeName = pointerType switch
                {
                    Win32.PT_TOUCH => "TOUCH",
                    Win32.PT_MOUSE => "MOUSE",
                    _ => $"TYPE({pointerType})"
                };
                LblPointerPenInfo.Text = $"WM_POINTER ({msgName}) • Type: {typeName}";
                AppendTesterLog($"[WM_POINTER {msgName}] {typeName}");
            }
        }
        catch { }
    }

    public void RefreshAllUi()
    {
        _suppressUiEvents = true;
        try
        {
            // Trigger configuration controls (Tab 1)
            SelectComboByTag(CmbTriggerButton, _settings.TriggerButton.ToString());
            SelectComboByTag(CmbTriggerGesture, _settings.TriggerGesture.ToString());
            LblMappedFirstUsage.Text = Win32.FormatHidUsageName(_settings.FirstButtonHidUsage == 0 ? Win32.HID_USAGE_BARREL_SWITCH : _settings.FirstButtonHidUsage);

            SldShortPressMax.Value = Math.Clamp(_settings.HoverShortPressMaxMs, 180, 800);
            SldHoldTrigger.Value = Math.Clamp(_settings.HoldTriggerMs, 120, 600);
            SldDoubleTap.Value = Math.Clamp(_settings.DoubleTapWindowMs, 200, 550);
            SldSubDelay.Value = Math.Clamp(_settings.SubRingHoverDelayMs, 40, 260);

            // General Settings controls (Tab 3)
            SldRingScale.Value = Math.Clamp(_settings.RingScale, 0.80, 1.35);
            SldRingOpacity.Value = Math.Clamp(_settings.RingOpacity, 0.75, 1.0);
            SldAnimSpeed.Value = Math.Clamp(_settings.AnimationSpeed, 0.60, 1.60);
            SldMagPull.Value = Math.Clamp(_settings.MagneticPullStrength, 0.0, 1.0);
            SldHoverArm.Value = Math.Clamp(_settings.HoverHoldArmWindowMs, 280, 850);
            UpdateSliderLabels();

            ChkMagneticPull.IsChecked = _settings.MagneticPullEnabled;
            ChkShowTooltips.IsChecked = _settings.ShowTooltips;
            ChkReducedMotion.IsChecked = _settings.ReducedMotion;
            ChkTriggersEnabled.IsChecked = _settings.TriggersEnabled;
            ChkStartWithWindows.IsChecked = StartupManager.IsEnabled();
            ChkAutoKeyboardText.IsChecked = _settings.AutoOpenCompactKeyboardOnText;
            ChkMouseDoubleRight.IsChecked = _settings.AllowMouseDoubleRightClick;
            ChkFallbackHotkey.IsChecked = _settings.EnableFallbackHotkey;
            ChkAutoCheckUpdates.IsChecked = _settings.AutoCheckUpdatesOnStartup;

            CmbActivationMode.SelectedIndex = _settings.ActivationMode switch
            {
                AppActivationMode.XournalOnly => 0,
                AppActivationMode.AllowedAppsOnly => 1,
                _ => 2
            };
            PanelAllowedApps.Visibility = _settings.ActivationMode == AppActivationMode.AllowedAppsOnly
                ? Visibility.Visible : Visibility.Collapsed;

            LstAllowedApps.ItemsSource = null;
            LstAllowedApps.ItemsSource = _settings.AllowedProcessNames;
        }
        finally
        {
            _suppressUiEvents = false;
        }

        RefreshOverviewStatus();
    }

    public void RefreshOverviewStatus()
    {
        bool hooksOk = _inputHook.IsMouseHookActive && _inputHook.IsHidPenActive;
        HookStatusText.Text = _inputHook.IsMouseHookActive
            ? (_inputHook.IsHidPenActive
                ? "Hooks: Active (HID Raw Pen + Hotkey • Zero Always-On Keylogger)"
                : "Hooks: Active (Mouse/Ink + Hotkey)")
            : "Hooks: Inactive";
        HookStatusText.Foreground = new SolidColorBrush(_inputHook.IsMouseHookActive
            ? Color.FromRgb(52, 211, 153)
            : Color.FromRgb(248, 113, 113));

        if (HeaderStatusText is not null && HeaderStatusDot is not null)
        {
            if (!_settings.TriggersEnabled)
            {
                HeaderStatusText.Text = "Triggers Paused";
                HeaderStatusDot.Fill = new SolidColorBrush(Color.FromRgb(148, 163, 184));
            }
            else if (_scrollLock.IsLocked)
            {
                HeaderStatusText.Text = "Scroll & Zoom Locked";
                HeaderStatusDot.Fill = new SolidColorBrush(Color.FromRgb(245, 158, 11));
            }
            else if (hooksOk)
            {
                HeaderStatusText.Text = "HID Pen Active";
                HeaderStatusDot.Fill = new SolidColorBrush(Color.FromRgb(52, 211, 153));
            }
            else
            {
                HeaderStatusText.Text = "Standby";
                HeaderStatusDot.Fill = new SolidColorBrush(Color.FromRgb(248, 113, 113));
            }
        }

        string btnLabel = _settings.TriggerButton switch
        {
            StylusTriggerButton.FirstBarrelButton => $"First Barrel ({Win32.FormatHidUsageName(_settings.FirstButtonHidUsage)})",
            StylusTriggerButton.BackEraserButton => "Back / Eraser Button",
            StylusTriggerButton.BothButtons => "Both Barrel Buttons",
            StylusTriggerButton.AnyBarrelButton => "Any Barrel Button",
            _ => "First Barrel Button"
        };
        string gestureLabel = _settings.TriggerGesture switch
        {
            StylusTriggerGesture.HoverShortPress => "Hover Short Press",
            StylusTriggerGesture.HoverHold => $"Hover Hold ({_settings.HoldTriggerMs} ms)",
            StylusTriggerGesture.HoverDoubleTap => "Hover Double-Tap",
            StylusTriggerGesture.DoubleRightClick => "Double Right-Click",
            _ => "Hover Short Press"
        };
        TriggerSummaryText.Text = $"Trigger: {btnLabel}  •  {gestureLabel}";
        TriggerHowToText.Text = _settings.TriggerGesture switch
        {
            StylusTriggerGesture.HoverShortPress =>
                $"HP Pen Trigger: Hover above Xournal++ and short-press your {btnLabel} to pop open the Action Ring—your back button stays free as the eraser, and touching the screen cancels so writing & right-click stay 100% untouched.",
            StylusTriggerGesture.HoverHold =>
                $"HP Pen Trigger: Hover above Xournal++ and hold {btnLabel} for {_settings.HoldTriggerMs} ms to open the Action Ring. Touching the screen cancels immediately so writing & right-click stay unaffected.",
            StylusTriggerGesture.HoverDoubleTap =>
                $"HP Pen Trigger: Hover above Xournal++ and quickly double-tap {btnLabel} to open the Action Ring. Normal writing and single right-click stay untouched.",
            _ =>
                $"Trigger Mode: Quick double right-click (or hover double-tap & hold {btnLabel} + touch screen), plus Ctrl+Alt+Space fallback."
        };

        var st = _bridge.LastState;
        BridgeStatusText.Text = st.BridgeResponded
            ? $"Xournal++ Bridge: Synced ({st.Tool})"
            : "Xournal++ Bridge: Installed & Standby";

        ActivationModeSummaryText.Text = _settings.ActivationMode switch
        {
            AppActivationMode.XournalOnly => "Activation: Xournal++ Only",
            AppActivationMode.AllowedAppsOnly => $"Activation: {_settings.AllowedProcessNames.Count} Selected App(s)",
            _ => "Activation: Everywhere (All Apps)"
        };

        ScrollLockStatusText.Text = _scrollLock.IsLocked
            ? (_scrollLock.IsHardwareTouchTaskReady
                ? "Scroll & Zoom: LOCKED (Hardware Touch Mute + Wheel)"
                : "Scroll & Zoom: LOCKED (Wheel + Zoom/Page Anchor)")
            : "Scroll & Zoom: Unlocked";
        ScrollLockStatusText.Foreground = new SolidColorBrush(_scrollLock.IsLocked
            ? Color.FromRgb(245, 158, 11)
            : Color.FromRgb(148, 163, 184));

        BtnToggleScrollLock.Content = _scrollLock.IsLocked ? "Unlock Scroll & Zoom" : "Lock Scroll & Zoom";
        BtnSetupTouchHardware.Content = _scrollLock.IsHardwareTouchTaskReady
            ? "Hardware Finger Mute: Ready"
            : "Enable Hardware Finger Mute (1-Time UAC)";

        if (!string.IsNullOrWhiteSpace(_scrollLock.DetectedTouchScreenId))
        {
            TouchHardwareInfoText.Text = _scrollLock.IsHardwareTouchTaskReady
                ? $"Hardware finger-touch mute is ready for {_scrollLock.DetectedTouchScreenId} (zero UAC prompts when toggling). Stylus pen stays 100% active and touch auto-unlocks whenever you leave Xournal++, sleep, or exit."
                : $"Zero-Admin Wheel/Trackpad + Xournal++ Zoom/Page Anchor Lock works immediately out of the box! For total driver-level finger mute on {_scrollLock.DetectedTouchScreenId} (keeping stylus 100% active), run the optional 1-time setup below.";
        }

        string startupState = StartupManager.IsEnabled() ? "Enabled" : "Disabled";
        TriggerStatsText.Text = $"Triggers: {_triggerCount} • Actions: {_bridge.TotalActionsExecuted}  |  Startup: {startupState}";
    }

    private void UpdateSliderLabels()
    {
        LblRingScale.Text = $"{SldRingScale.Value:0.00}x";
        LblRingOpacity.Text = $"{(int)Math.Round(SldRingOpacity.Value * 100)}%";
        LblAnimSpeed.Text = $"{SldAnimSpeed.Value:0.00}x";
        LblMagPull.Text = $"{(int)Math.Round(SldMagPull.Value * 100)}%";
        LblShortPressMax.Text = $"{(int)SldShortPressMax.Value} ms";
        LblHoldTrigger.Text = $"{(int)SldHoldTrigger.Value} ms";
        LblDoubleTap.Text = $"{(int)SldDoubleTap.Value} ms";
        LblHoverArm.Text = $"{(int)SldHoverArm.Value} ms";
        LblSubDelay.Text = $"{(int)SldSubDelay.Value} ms";
    }

    // =========================================================================
    // Live Stylus Button Tester & Trigger Rework (Tab 1)
    // =========================================================================
    private void MainTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || MainTabs is null) return;
        if (!ReferenceEquals(e.Source, MainTabs)) return;

        if (MainTabs.SelectedIndex != 1)
        {
            StopLiveTesterCapture();
        }
    }

    private void TriggerConfig_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || _settings is null || CmbTriggerButton is null || CmbTriggerGesture is null) return;

        if (CmbTriggerButton.SelectedItem is ComboBoxItem bi && bi.Tag is string bTag &&
            Enum.TryParse<StylusTriggerButton>(bTag, out var btn))
        {
            _settings.TriggerButton = btn;
        }

        if (CmbTriggerGesture.SelectedItem is ComboBoxItem gi && gi.Tag is string gTag &&
            Enum.TryParse<StylusTriggerGesture>(gTag, out var gest))
        {
            _settings.TriggerGesture = gest;
        }

        _settings.Save();
        _inputHook.ApplySettings();
        SettingsChanged?.Invoke();
        RefreshOverviewStatus();
    }

    private void ToggleLiveCapture_Click(object sender, RoutedEventArgs e)
    {
        if (_inputHook.LiveTesterCaptureActive && !_autoDetectingFirstButton)
        {
            StopLiveTesterCapture();
        }
        else
        {
            _autoDetectingFirstButton = false;
            _inputHook.LiveTesterCaptureActive = true;
            UpdateLiveCaptureButtons();
            AppendTesterLog("[TEST MODE ON] Ring triggers paused safely while you inspect your HP stylus buttons.");
        }
    }

    private void AutoDetectFirstButton_Click(object sender, RoutedEventArgs e)
    {
        if (_autoDetectingFirstButton)
        {
            StopLiveTesterCapture();
            TxtAutoDetectHint.Text = "Auto-detect cancelled. Your current First Button HID mapping was kept.";
            return;
        }

        _autoDetectingFirstButton = true;
        _inputHook.LiveTesterCaptureActive = true;
        UpdateLiveCaptureButtons();
        TxtAutoDetectHint.Text = "Listening now... Hover your HP stylus over the screen and press ONLY your first (front/lower) barrel button!";
        TxtAutoDetectHint.Foreground = PillActiveFg;
        AppendTesterLog("[AUTO-DETECT] Waiting for next pen barrel button press...");
    }

    private void ResetFirstUsage_Click(object sender, RoutedEventArgs e)
    {
        _autoDetectingFirstButton = false;
        _settings.FirstButtonHidUsage = Win32.HID_USAGE_BARREL_SWITCH;
        _settings.Save();
        _inputHook.ApplySettings();
        LblMappedFirstUsage.Text = Win32.FormatHidUsageName(_settings.FirstButtonHidUsage);
        TxtAutoDetectHint.Text = "Reset First Button HID usage back to default Barrel 1 (0x44).";
        TxtAutoDetectHint.Foreground = PillIdleFg;
        UpdateLiveCaptureButtons();
        RefreshOverviewStatus();
    }

    private void ClearTesterLog_Click(object sender, RoutedEventArgs e)
    {
        LstTesterLog.Items.Clear();
        _lastLoggedHidMask = -1;
        _lastLoggedPenFlags = uint.MaxValue;
    }

    private void StopLiveTesterCapture()
    {
        _autoDetectingFirstButton = false;
        if (_inputHook is not null)
        {
            _inputHook.LiveTesterCaptureActive = false;
            _inputHook.ResetState();
        }
        UpdateLiveCaptureButtons();
    }

    private void UpdateLiveCaptureButtons()
    {
        if (BtnToggleLiveCapture is null || BtnAutoDetectFirst is null) return;

        bool active = _inputHook.LiveTesterCaptureActive;
        BtnToggleLiveCapture.Content = active && !_autoDetectingFirstButton
            ? "Stop Safe Test Mode"
            : "Start Safe Test Mode";

        BtnAutoDetectFirst.Content = _autoDetectingFirstButton
            ? "Listening... (Click to Cancel)"
            : "Auto-Detect First Button";
    }

    private void OnLiveHidPenSnapshot(HidPenSnapshot snap)
    {
        if (!IsVisible || MainTabs.SelectedIndex != 1)
            return;

        Dispatcher.BeginInvoke(() =>
        {
            if (!IsVisible || MainTabs.SelectedIndex != 1) return;

            SetHidPill(PillInRange, TxtPillInRange, snap.InRange, warn: false);
            SetHidPill(PillTip, TxtPillTip, snap.TipDown, warn: true);
            SetHidPill(PillBarrel1, TxtPillBarrel1, snap.Barrel1Down, warn: false);
            SetHidPill(PillBarrel2, TxtPillBarrel2, snap.Barrel2Down, warn: false);
            SetHidPill(PillEraser, TxtPillEraser, snap.EraserDown, warn: true);
            SetHidPill(PillInvert, TxtPillInvert, snap.InvertDown, warn: true);

            string usagesText = snap.ActiveUsages is { Length: > 0 }
                ? string.Join(", ", snap.ActiveUsages.Select(Win32.FormatHidUsageName))
                : "None (Pen out of hover range)";
            string posText = snap.HasScreenPosition ? $"  •  Pen Tip: ({snap.ScreenX}, {snap.ScreenY})" : "";
            LblLiveHidUsages.Text = $"HID: {usagesText}{posText}";

            bool matchesTrigger = _inputHook.TriggerEngine.EvaluateTargetButtonDown(in snap);
            LblTriggerMatchStatus.Text = matchesTrigger ? "Trigger Match: ACTIVE" : "Trigger Match: Idle";
            LblTriggerMatchStatus.Foreground = matchesTrigger ? PillActiveFg : PillIdleFg;

            // Handle 1-click Auto-Detect First Button
            if (_autoDetectingFirstButton && snap.InRange && snap.ActiveUsages is { Length: > 0 })
            {
                ushort detected = 0;
                foreach (ushort u in snap.ActiveUsages)
                {
                    if (u != Win32.HID_USAGE_IN_RANGE && u != Win32.HID_USAGE_TIP_SWITCH)
                    {
                        detected = u;
                        break;
                    }
                }

                if (detected != 0)
                {
                    _autoDetectingFirstButton = false;
                    _inputHook.LiveTesterCaptureActive = false;
                    _inputHook.ResetState();
                    _settings.FirstButtonHidUsage = detected;
                    _settings.TriggerButton = StylusTriggerButton.FirstBarrelButton;
                    _settings.Save();
                    _inputHook.ApplySettings();

                    _suppressUiEvents = true;
                    SelectComboByTag(CmbTriggerButton, StylusTriggerButton.FirstBarrelButton.ToString());
                    _suppressUiEvents = false;

                    string name = Win32.FormatHidUsageName(detected);
                    LblMappedFirstUsage.Text = name;
                    TxtAutoDetectHint.Text = $"Detected & saved First Button as {name}! Hover & short-press it in Xournal++ to open the ring.";
                    TxtAutoDetectHint.Foreground = PillActiveFg;
                    UpdateLiveCaptureButtons();
                    RefreshOverviewStatus();
                    AppendTesterLog($"[AUTO-DETECTED] Mapped First Button → {name} (saved & active immediately)");
                }
            }

            // Log ONLY state transitions so 200Hz hover packets never spam the event feed
            int mask = (snap.InRange ? 1 : 0)
                     | (snap.TipDown ? 2 : 0)
                     | (snap.Barrel1Down ? 4 : 0)
                     | (snap.Barrel2Down ? 8 : 0)
                     | (snap.EraserDown ? 16 : 0)
                     | (snap.InvertDown ? 32 : 0);
            if (mask != _lastLoggedHidMask)
            {
                _lastLoggedHidMask = mask;
                AppendTesterLog($"[HID Pen] {usagesText}{(matchesTrigger ? "  ★ TRIGGER MATCH" : "")}");
            }
        });
    }

    private void OnLiveMouseEvent(string summary)
    {
        if (!IsVisible || MainTabs.SelectedIndex != 1) return;
        Dispatcher.BeginInvoke(() => AppendTesterLog($"[Mouse Hook] {summary}"));
    }

    private static void SetHidPill(Border border, TextBlock label, bool active, bool warn)
    {
        if (active)
        {
            border.Background = warn ? PillWarnBg : PillActiveBg;
            border.BorderBrush = warn ? PillWarnBorder : PillActiveBorder;
            label.Foreground = warn ? PillWarnFg : PillActiveFg;
        }
        else
        {
            border.Background = PillIdleBg;
            border.BorderBrush = PillIdleBorder;
            label.Foreground = PillIdleFg;
        }
    }

    private void AppendTesterLog(string line)
    {
        string stamped = $"{DateTime.Now:HH:mm:ss.fff}  {line}";
        LstTesterLog.Items.Insert(0, stamped);
        while (LstTesterLog.Items.Count > 80)
        {
            LstTesterLog.Items.RemoveAt(LstTesterLog.Items.Count - 1);
        }
    }

    // =========================================================================
    // Visual Ring & Sub-Menu Editor Logic (Tab 2)
    // =========================================================================
    private void InitializeEditorDropdowns()
    {
        var actionKindItems = new (RingActionKind Kind, string Label)[]
        {
            (RingActionKind.XournalCommand, "Xournal++ Action"),
            (RingActionKind.OpenUrlOrApp, "Open URL / App (e.g. Gemini)"),
            (RingActionKind.CustomShortcut, "Custom Keyboard Shortcut"),
            (RingActionKind.ToggleScrollZoomLock, "Toggle Scroll & Zoom Lock"),
            (RingActionKind.OpenCompactKeyboard, "Open Compact Touch Keyboard"),
            (RingActionKind.OpenClipboardHistory, "Clipboard History (Win+V)"),
            (RingActionKind.TextToolWithOptionalKeyboard, "Text Tool + Compact Keyboard")
        };

        foreach (var (kind, label) in actionKindItems)
        {
            CmbMainActionKind.Items.Add(new ComboBoxItem { Content = label, Tag = kind });
            CmbSubActionKind.Items.Add(new ComboBoxItem { Content = label, Tag = kind });
        }

        CmbSubIcon.Items.Add(new ComboBoxItem { Content = "(None / Use Swatch or Dot)", Tag = "" });
        foreach (var ic in IconLibrary.All)
        {
            CmbMainIcon.Items.Add(new ComboBoxItem { Content = ic.DisplayName, Tag = ic.Key });
            CmbSubIcon.Items.Add(new ComboBoxItem { Content = ic.DisplayName, Tag = ic.Key });
        }

        foreach (var preset in XournalActionCatalog.All)
        {
            CmbMainXournalPreset.Items.Add(new ComboBoxItem { Content = preset.DisplayName, Tag = preset });
            CmbSubXournalPreset.Items.Add(new ComboBoxItem { Content = preset.DisplayName, Tag = preset });
        }
    }

    private void PopulateMainSlicesList(int selectIndex)
    {
        _suppressUiEvents = true;
        try
        {
            MainSlicesList.Items.Clear();
            for (int i = 0; i < _workingLayout.Count; i++)
            {
                var item = _workingLayout[i];
                string subTag = item.SubItems.Count > 0 ? $"  ({item.SubItems.Count} sub)" : "";
                MainSlicesList.Items.Add($"{i + 1}. {item.Label}{subTag}");
            }
            if (_workingLayout.Count > 0)
            {
                MainSlicesList.SelectedIndex = Math.Clamp(selectIndex, 0, _workingLayout.Count - 1);
            }
        }
        finally
        {
            _suppressUiEvents = false;
        }

        LoadSelectedMainIntoInspector();
        RenderEditorPreview();
    }

    private RingMainItem? SelectedMain =>
        MainSlicesList.SelectedIndex >= 0 && MainSlicesList.SelectedIndex < _workingLayout.Count
            ? _workingLayout[MainSlicesList.SelectedIndex] : null;

    private RingSubItem? SelectedSub =>
        SelectedMain is not null && SubItemsList.SelectedIndex >= 0 && SubItemsList.SelectedIndex < SelectedMain.SubItems.Count
            ? SelectedMain.SubItems[SubItemsList.SelectedIndex] : null;

    private void MainSlicesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        LoadSelectedMainIntoInspector();
        RenderEditorPreview();
    }

    private void LoadSelectedMainIntoInspector()
    {
        var item = SelectedMain;
        if (item is null) return;

        _suppressUiEvents = true;
        try
        {
            TxtMainLabel.Text = item.Label;
            TxtMainSubLabel.Text = item.SubLabel ?? "";
            TxtMainAccent.Text = item.AccentHex;
            TxtMainShortcut.Text = item.DirectAction.Shortcut;
            TxtMainUrlOrApp.Text = item.DirectAction.UrlOrApp;
            TxtMainWindowMatch.Text = item.DirectAction.WindowMatch;

            SelectComboByTag(CmbMainActionKind, item.DirectAction.Kind);
            SelectComboByTag(CmbMainIcon, item.IconKey);
            SelectXournalPreset(CmbMainXournalPreset, item.DirectAction.Command, item.DirectAction.Arg1);
            UpdateMainActionVisibility(item.DirectAction.Kind);

            PopulateSubItemsList(selectIndex: 0);
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private void PopulateSubItemsList(int selectIndex)
    {
        var main = SelectedMain;
        SubItemsList.Items.Clear();
        if (main is null) return;

        for (int i = 0; i < main.SubItems.Count; i++)
        {
            SubItemsList.Items.Add($"{i + 1}. {main.SubItems[i].Label}");
        }

        if (main.SubItems.Count > 0)
        {
            SubItemsList.SelectedIndex = Math.Clamp(selectIndex, 0, main.SubItems.Count - 1);
            PanelSubInspector.IsEnabled = true;
            LoadSelectedSubIntoInspector();
        }
        else
        {
            PanelSubInspector.IsEnabled = false;
            TxtSubLabel.Text = "";
            TxtSubShortcut.Text = "";
            TxtSubUrlOrApp.Text = "";
            TxtSubWindowMatch.Text = "";
            TxtSubSwatch.Text = "";
            TxtSubBadge.Text = "";
            TxtSubSizeDot.Text = "";
        }
    }

    private void SubItemsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        LoadSelectedSubIntoInspector();
    }

    private void LoadSelectedSubIntoInspector()
    {
        var sub = SelectedSub;
        if (sub is null)
        {
            PanelSubInspector.IsEnabled = false;
            return;
        }

        bool prev = _suppressUiEvents;
        _suppressUiEvents = true;
        try
        {
            PanelSubInspector.IsEnabled = true;
            TxtSubLabel.Text = sub.Label;
            TxtSubShortcut.Text = sub.Action.Shortcut;
            TxtSubUrlOrApp.Text = sub.Action.UrlOrApp;
            TxtSubWindowMatch.Text = sub.Action.WindowMatch;
            TxtSubSwatch.Text = sub.SwatchHex ?? "";
            TxtSubBadge.Text = sub.BadgeText ?? "";
            TxtSubSizeDot.Text = sub.SizeDotDiameter > 0 ? sub.SizeDotDiameter.ToString("0.#") : "";

            SelectComboByTag(CmbSubActionKind, sub.Action.Kind);
            SelectComboByTag(CmbSubIcon, sub.IconKey ?? "");
            SelectXournalPreset(CmbSubXournalPreset, sub.Action.Command, sub.Action.Arg1);
            UpdateSubActionVisibility(sub.Action.Kind);
        }
        finally
        {
            _suppressUiEvents = prev;
        }
    }

    private void MainField_Changed(object sender, EventArgs e)
    {
        if (_suppressUiEvents || SelectedMain is null) return;
        var m = SelectedMain;
        m.Label = string.IsNullOrWhiteSpace(TxtMainLabel.Text) ? "Action" : TxtMainLabel.Text.Trim();
        m.SubLabel = TxtMainSubLabel.Text.Trim();
        m.AccentHex = string.IsNullOrWhiteSpace(TxtMainAccent.Text) ? "#00C8A8" : TxtMainAccent.Text.Trim();
        m.DirectAction.Shortcut = TxtMainShortcut.Text.Trim();
        m.DirectAction.UrlOrApp = TxtMainUrlOrApp.Text.Trim();
        m.DirectAction.WindowMatch = TxtMainWindowMatch.Text.Trim();
        if (CmbMainIcon.SelectedItem is ComboBoxItem ic && ic.Tag is string key)
            m.IconKey = key;

        int idx = MainSlicesList.SelectedIndex;
        _suppressUiEvents = true;
        string subTag = m.SubItems.Count > 0 ? $"  ({m.SubItems.Count} sub)" : "";
        MainSlicesList.Items[idx] = $"{idx + 1}. {m.Label}{subTag}";
        MainSlicesList.SelectedIndex = idx;
        _suppressUiEvents = false;
        RenderEditorPreview();
    }

    private void MainActionKind_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || SelectedMain is null) return;
        if (CmbMainActionKind.SelectedItem is ComboBoxItem ci && ci.Tag is RingActionKind kind)
        {
            SelectedMain.DirectAction.Kind = kind;
            SelectedMain.IsScrollLockSlot = kind == RingActionKind.ToggleScrollZoomLock;
            UpdateMainActionVisibility(kind);
        }
    }

    private void MainXournalPreset_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || SelectedMain is null) return;
        if (CmbMainXournalPreset.SelectedItem is ComboBoxItem ci && ci.Tag is XournalActionPreset preset)
        {
            SelectedMain.DirectAction.Command = preset.Command;
            SelectedMain.DirectAction.Arg1 = preset.Arg1;
        }
    }

    private void SubField_Changed(object sender, EventArgs e)
    {
        if (_suppressUiEvents || SelectedSub is null) return;
        var s = SelectedSub;
        s.Label = string.IsNullOrWhiteSpace(TxtSubLabel.Text) ? "Sub Action" : TxtSubLabel.Text.Trim();
        s.Action.Shortcut = TxtSubShortcut.Text.Trim();
        s.Action.UrlOrApp = TxtSubUrlOrApp.Text.Trim();
        s.Action.WindowMatch = TxtSubWindowMatch.Text.Trim();
        s.SwatchHex = string.IsNullOrWhiteSpace(TxtSubSwatch.Text) ? null : TxtSubSwatch.Text.Trim();
        s.BadgeText = string.IsNullOrWhiteSpace(TxtSubBadge.Text) ? null : TxtSubBadge.Text.Trim();
        s.SizeDotDiameter = double.TryParse(TxtSubSizeDot.Text, out double d) && d > 0 ? Math.Clamp(d, 4, 24) : 0;

        if (CmbSubIcon.SelectedItem is ComboBoxItem ic && ic.Tag is string key)
            s.IconKey = string.IsNullOrWhiteSpace(key) ? null : key;

        int idx = SubItemsList.SelectedIndex;
        _suppressUiEvents = true;
        SubItemsList.Items[idx] = $"{idx + 1}. {s.Label}";
        SubItemsList.SelectedIndex = idx;
        _suppressUiEvents = false;
        RenderEditorPreview();
    }

    private void SubActionKind_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || SelectedSub is null) return;
        if (CmbSubActionKind.SelectedItem is ComboBoxItem ci && ci.Tag is RingActionKind kind)
        {
            SelectedSub.Action.Kind = kind;
            UpdateSubActionVisibility(kind);
        }
    }

    private void SubXournalPreset_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || SelectedSub is null) return;
        if (CmbSubXournalPreset.SelectedItem is ComboBoxItem ci && ci.Tag is XournalActionPreset preset)
        {
            SelectedSub.Action.Command = preset.Command;
            SelectedSub.Action.Arg1 = preset.Arg1;
        }
    }

    private void UpdateMainActionVisibility(RingActionKind kind)
    {
        PanelMainXournalPreset.Visibility = kind is RingActionKind.XournalCommand or RingActionKind.TextToolWithOptionalKeyboard
            ? Visibility.Visible : Visibility.Collapsed;
        PanelMainShortcut.Visibility = kind == RingActionKind.CustomShortcut
            ? Visibility.Visible : Visibility.Collapsed;
        PanelMainUrlOrApp.Visibility = kind == RingActionKind.OpenUrlOrApp
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateSubActionVisibility(RingActionKind kind)
    {
        PanelSubXournalPreset.Visibility = kind is RingActionKind.XournalCommand or RingActionKind.TextToolWithOptionalKeyboard
            ? Visibility.Visible : Visibility.Collapsed;
        PanelSubShortcut.Visibility = kind == RingActionKind.CustomShortcut
            ? Visibility.Visible : Visibility.Collapsed;
        PanelSubUrlOrApp.Visibility = kind == RingActionKind.OpenUrlOrApp
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddMainSlice_Click(object sender, RoutedEventArgs e)
    {
        if (_workingLayout.Count >= 14)
        {
            EditorStatusText.Text = "Maximum 14 main slices recommended for clean stylus tapping.";
            return;
        }
        _workingLayout.Add(new RingMainItem
        {
            Id = "custom_" + Guid.NewGuid().ToString("N")[..6],
            Label = "New Action",
            SubLabel = "Custom",
            IconKey = "bolt",
            AccentHex = "#00C8A8",
            DirectAction = new RingAction { Kind = RingActionKind.CustomShortcut, Shortcut = "Ctrl+S" }
        });
        PopulateMainSlicesList(_workingLayout.Count - 1);
    }

    private void MoveMainUp_Click(object sender, RoutedEventArgs e)
    {
        int i = MainSlicesList.SelectedIndex;
        if (i <= 0) return;
        (_workingLayout[i - 1], _workingLayout[i]) = (_workingLayout[i], _workingLayout[i - 1]);
        PopulateMainSlicesList(i - 1);
    }

    private void MoveMainDown_Click(object sender, RoutedEventArgs e)
    {
        int i = MainSlicesList.SelectedIndex;
        if (i < 0 || i >= _workingLayout.Count - 1) return;
        (_workingLayout[i + 1], _workingLayout[i]) = (_workingLayout[i], _workingLayout[i + 1]);
        PopulateMainSlicesList(i + 1);
    }

    private void DeleteMainSlice_Click(object sender, RoutedEventArgs e)
    {
        int i = MainSlicesList.SelectedIndex;
        if (i < 0 || _workingLayout.Count <= 3)
        {
            EditorStatusText.Text = "Keep at least 3 slices on the main ring.";
            return;
        }
        _workingLayout.RemoveAt(i);
        PopulateMainSlicesList(Math.Min(i, _workingLayout.Count - 1));
    }

    private void AddSubItem_Click(object sender, RoutedEventArgs e)
    {
        var main = SelectedMain;
        if (main is null) return;
        if (main.SubItems.Count >= 12)
        {
            EditorStatusText.Text = "Maximum 12 sub-items per slice recommended.";
            return;
        }
        main.SubItems.Add(new RingSubItem
        {
            Id = "sub_" + Guid.NewGuid().ToString("N")[..6],
            Label = "New Sub-Item",
            IconKey = "bolt",
            AccentHex = main.AccentHex,
            Action = new RingAction { Kind = RingActionKind.XournalCommand, Command = "pen" }
        });
        int mainIdx = MainSlicesList.SelectedIndex;
        PopulateMainSlicesList(mainIdx);
        PopulateSubItemsList(main.SubItems.Count - 1);
    }

    private void MoveSubUp_Click(object sender, RoutedEventArgs e)
    {
        var main = SelectedMain;
        int i = SubItemsList.SelectedIndex;
        if (main is null || i <= 0) return;
        (main.SubItems[i - 1], main.SubItems[i]) = (main.SubItems[i], main.SubItems[i - 1]);
        PopulateSubItemsList(i - 1);
        RenderEditorPreview();
    }

    private void MoveSubDown_Click(object sender, RoutedEventArgs e)
    {
        var main = SelectedMain;
        int i = SubItemsList.SelectedIndex;
        if (main is null || i < 0 || i >= main.SubItems.Count - 1) return;
        (main.SubItems[i + 1], main.SubItems[i]) = (main.SubItems[i], main.SubItems[i + 1]);
        PopulateSubItemsList(i + 1);
        RenderEditorPreview();
    }

    private void DeleteSubItem_Click(object sender, RoutedEventArgs e)
    {
        var main = SelectedMain;
        int i = SubItemsList.SelectedIndex;
        if (main is null || i < 0 || i >= main.SubItems.Count) return;
        main.SubItems.RemoveAt(i);
        int mainIdx = MainSlicesList.SelectedIndex;
        PopulateMainSlicesList(mainIdx);
        PopulateSubItemsList(Math.Min(i, main.SubItems.Count - 1));
    }

    private void SaveLayout_Click(object sender, RoutedEventArgs e)
    {
        if (!RingLayoutStore.ValidateLayout(_workingLayout, out var validationError))
        {
            EditorStatusText.Text = $"Cannot save: {validationError}";
            EditorStatusText.Foreground = new SolidColorBrush(Color.FromRgb(248, 113, 113));
            return;
        }

        var saved = _workingLayout.Select(i => i.Clone()).ToList();
        RingLayoutStore.Save(saved);
        LayoutSaved?.Invoke(saved);
        EditorStatusText.Foreground = PillActiveFg;
        EditorStatusText.Text = $"Validated & saved {saved.Count} slices cleanly! Your Action Ring is updated immediately.";
    }

    private void ResetLayout_Click(object sender, RoutedEventArgs e)
    {
        var res = MessageBox.Show(
            "Reset all slices and sub-menus back to the default TatchiPen Ringu layout (including Gemini)?",
            AppPaths.AppDisplayName,
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (res != MessageBoxResult.Yes) return;

        _workingLayout = RingLayoutStore.ResetToDefaults();
        LayoutSaved?.Invoke(_workingLayout.Select(i => i.Clone()).ToList());
        PopulateMainSlicesList(0);
        EditorStatusText.Text = "Restored default TatchiPen Ringu layout.";
    }

    private void CaptureMainShortcut_Click(object sender, RoutedEventArgs e)
    {
        _capturingMainShortcut = true;
        _capturingSubShortcut = false;
        BtnCaptureMainShortcut.Content = "Press keys...";
    }

    private void CaptureSubShortcut_Click(object sender, RoutedEventArgs e)
    {
        _capturingSubShortcut = true;
        _capturingMainShortcut = false;
        BtnCaptureSubShortcut.Content = "Press...";
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_capturingMainShortcut && !_capturingSubShortcut) return;

        Key k = e.Key == Key.System ? e.SystemKey : e.Key;
        if (k is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)
            return;

        e.Handled = true;
        var parts = new List<string>();
        var mods = Keyboard.Modifiers;
        if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (mods.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(FormatKeyName(k));

        string chord = string.Join("+", parts);
        if (_capturingMainShortcut)
        {
            _capturingMainShortcut = false;
            BtnCaptureMainShortcut.Content = "Record Keys";
            TxtMainShortcut.Text = chord;
        }
        else if (_capturingSubShortcut)
        {
            _capturingSubShortcut = false;
            BtnCaptureSubShortcut.Content = "Record";
            TxtSubShortcut.Text = chord;
        }
    }

    private static string FormatKeyName(Key k)
    {
        string s = k.ToString();
        if (s.Length == 2 && s[0] == 'D' && char.IsDigit(s[1])) return s[1].ToString();
        return s;
    }

    private void RenderEditorPreview()
    {
        EditorPreviewCanvas.Children.Clear();
        double cx = EditorPreviewCanvas.Width / 2.0;
        double cy = EditorPreviewCanvas.Height / 2.0;
        double r = 79.0;
        double bSize = 30.0;

        // Subtle frosted donut backdrop matching live Action Ring
        var donut = new CombinedGeometry(
            GeometryCombineMode.Exclude,
            new EllipseGeometry(new Point(cx, cy), r + 21, r + 21),
            new EllipseGeometry(new Point(cx, cy), r - 20, r - 20));
        EditorPreviewCanvas.Children.Add(new Path
        {
            Data = donut,
            Fill = new SolidColorBrush(Color.FromArgb(180, 22, 27, 37)),
            Stroke = new SolidColorBrush(Color.FromArgb(42, 255, 255, 255)),
            StrokeThickness = 1
        });

        var center = new Ellipse
        {
            Width = 22,
            Height = 22,
            Fill = new SolidColorBrush(Color.FromRgb(24, 29, 40)),
            Stroke = new SolidColorBrush(Color.FromArgb(72, 255, 255, 255)),
            StrokeThickness = 1
        };
        Canvas.SetLeft(center, cx - 11);
        Canvas.SetTop(center, cy - 11);
        EditorPreviewCanvas.Children.Add(center);

        int selIdx = MainSlicesList.SelectedIndex;
        for (int i = 0; i < _workingLayout.Count; i++)
        {
            var item = _workingLayout[i];
            var pt = RingGeometry.GetMainSlotCenter(cx, cy, i, _workingLayout.Count, r);
            bool selected = i == selIdx;
            var accent = ParseHex(item.AccentHex, Color.FromRgb(0, 200, 168));
            bool isGemini = string.Equals(item.IconKey, "gemini", StringComparison.OrdinalIgnoreCase);

            var iconPath = new Path
            {
                Data = Geometry.Parse(item.ResolveIconPath()),
                Stroke = isGemini ? new SolidColorBrush(accent) : Brushes.White,
                Fill = isGemini ? new SolidColorBrush(accent) : Brushes.Transparent,
                StrokeThickness = isGemini ? 0.6 : 1.7,
                Width = 14,
                Height = 14,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            int captureIndex = i;
            var bubble = new Border
            {
                Width = bSize,
                Height = bSize,
                CornerRadius = new CornerRadius(bSize / 2.0),
                Background = new SolidColorBrush(selected ? Color.FromRgb(42, 54, 72) : Color.FromRgb(30, 36, 48)),
                BorderBrush = new SolidColorBrush(selected ? accent : Color.FromArgb(72, 255, 255, 255)),
                BorderThickness = new Thickness(selected ? 2.2 : 1.0),
                Cursor = Cursors.Hand,
                ToolTip = $"{item.Label} ({item.SubItems.Count} sub-items)",
                Child = iconPath
            };
            bubble.MouseLeftButtonDown += (_, _) => MainSlicesList.SelectedIndex = captureIndex;
            Canvas.SetLeft(bubble, pt.X - bSize / 2.0);
            Canvas.SetTop(bubble, pt.Y - bSize / 2.0);
            EditorPreviewCanvas.Children.Add(bubble);
        }
    }

    // =========================================================================
    // General Settings & Per-App Activation (Tab 3)
    // =========================================================================
    private void SliderSetting_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressUiEvents || _settings is null || SldSubDelay is null || SldHoverArm is null || SldShortPressMax is null) return;
        _settings.RingScale = Math.Round(SldRingScale.Value, 2);
        _settings.RingOpacity = Math.Round(SldRingOpacity.Value, 2);
        _settings.AnimationSpeed = Math.Round(SldAnimSpeed.Value, 2);
        _settings.MagneticPullStrength = Math.Round(SldMagPull.Value, 2);
        _settings.HoverShortPressMaxMs = (int)Math.Round(SldShortPressMax.Value);
        _settings.HoldTriggerMs = (int)Math.Round(SldHoldTrigger.Value);
        _settings.DoubleTapWindowMs = (int)Math.Round(SldDoubleTap.Value);
        _settings.HoverHoldArmWindowMs = (int)Math.Round(SldHoverArm.Value);
        _settings.SubRingHoverDelayMs = (int)Math.Round(SldSubDelay.Value);
        UpdateSliderLabels();
        _settings.Save();
        _inputHook.ApplySettings();
        SettingsChanged?.Invoke();
        RefreshOverviewStatus();
    }

    private void SettingCheckChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || _settings is null || ChkAutoCheckUpdates is null || ChkFallbackHotkey is null) return;
        _settings.MagneticPullEnabled = ChkMagneticPull.IsChecked == true;
        _settings.ShowTooltips = ChkShowTooltips.IsChecked == true;
        _settings.ReducedMotion = ChkReducedMotion.IsChecked == true;
        _settings.TriggersEnabled = ChkTriggersEnabled.IsChecked == true;
        _settings.StartWithWindows = ChkStartWithWindows.IsChecked == true;
        _settings.AutoOpenCompactKeyboardOnText = ChkAutoKeyboardText.IsChecked == true;
        _settings.AllowMouseDoubleRightClick = ChkMouseDoubleRight.IsChecked == true;
        _settings.EnableFallbackHotkey = ChkFallbackHotkey.IsChecked == true;
        _settings.AutoCheckUpdatesOnStartup = ChkAutoCheckUpdates.IsChecked == true;
        _settings.Save();
        _inputHook.ApplySettings();
        StartupManager.SetEnabled(_settings.StartWithWindows);
        SettingsChanged?.Invoke();
        RefreshOverviewStatus();
    }

    private void ActivationMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        if (CmbActivationMode.SelectedItem is ComboBoxItem ci && ci.Tag is string tag && Enum.TryParse<AppActivationMode>(tag, out var mode))
        {
            _settings.ActivationMode = mode;
            _settings.Save();
            PanelAllowedApps.Visibility = mode == AppActivationMode.AllowedAppsOnly ? Visibility.Visible : Visibility.Collapsed;
            SettingsChanged?.Invoke();
            RefreshOverviewStatus();
        }
    }

    private void RefreshRunningApps()
    {
        try
        {
            var names = Process.GetProcesses()
                .Where(p => p.MainWindowHandle != IntPtr.Zero && !string.IsNullOrWhiteSpace(p.ProcessName))
                .Select(p => p.ProcessName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n)
                .ToList();
            CmbRunningApps.ItemsSource = names;
            if (names.Count > 0) CmbRunningApps.SelectedIndex = 0;
        }
        catch { }
    }

    private void AddAllowedApp_Click(object sender, RoutedEventArgs e)
    {
        var name = AppSettings.NormalizeProcName(TxtNewAllowedApp.Text);
        if (!InputSanitizer.IsValidProcessName(name)) return;
        if (!_settings.AllowedProcessNames.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            _settings.AllowedProcessNames.Add(name);
            _settings.Save();
            LstAllowedApps.ItemsSource = null;
            LstAllowedApps.ItemsSource = _settings.AllowedProcessNames;
            RefreshOverviewStatus();
        }
        TxtNewAllowedApp.Text = "";
    }

    private void AddRunningApp_Click(object sender, RoutedEventArgs e)
    {
        if (CmbRunningApps.SelectedItem is not string name || string.IsNullOrWhiteSpace(name)) return;
        if (!_settings.AllowedProcessNames.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            _settings.AllowedProcessNames.Add(name);
            _settings.Save();
            LstAllowedApps.ItemsSource = null;
            LstAllowedApps.ItemsSource = _settings.AllowedProcessNames;
            RefreshOverviewStatus();
        }
    }

    private void RemoveAllowedApp_Click(object sender, RoutedEventArgs e)
    {
        if (LstAllowedApps.SelectedItem is not string name) return;
        _settings.AllowedProcessNames.RemoveAll(x => x.Equals(name, StringComparison.OrdinalIgnoreCase));
        _settings.Save();
        LstAllowedApps.ItemsSource = null;
        LstAllowedApps.ItemsSource = _settings.AllowedProcessNames;
        RefreshOverviewStatus();
    }

    // =========================================================================
    // Overview & Updates Actions
    // =========================================================================
    public async Task TriggerUpdateCheckAsync()
    {
        BtnCheckUpdates.IsEnabled = false;
        BtnInstallUpdate.Visibility = Visibility.Collapsed;
        UpdateStatusText.Text = "Checking GitHub Releases...";
        try
        {
            var res = await _updater.CheckForUpdatesAsync();
            _latestUpdateCheck = res;
            UpdateStatusText.Text = res.Message;
            if (res.UpdateAvailable && (!string.IsNullOrWhiteSpace(res.DownloadUrl) || !string.IsNullOrWhiteSpace(res.InstallerUrl)))
            {
                BtnInstallUpdate.Content = $"Install v{res.LatestVersion}";
                BtnInstallUpdate.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            BtnCheckUpdates.IsEnabled = true;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        StopLiveTesterCapture();
        if (!_allowRealClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        StopLiveTesterCapture();
        try { _inputHook.LivePenSnapshotReceived -= OnLiveHidPenSnapshot; } catch { }
        try { _inputHook.LiveMouseEventReceived -= OnLiveMouseEvent; } catch { }
        try { _hwndSource?.RemoveHook(WndProc); } catch { }
        base.OnClosed(e);
    }

    private void TestRing_Click(object sender, RoutedEventArgs e) => TestRingRequested?.Invoke();
    private void GoToTester_Click(object sender, RoutedEventArgs e) => SelectTab(1);
    private void GoToEditor_Click(object sender, RoutedEventArgs e) => SelectTab(2);

    private async void ToggleScrollLock_Click(object sender, RoutedEventArgs e)
    {
        await _scrollLock.ToggleAsync();
        RefreshOverviewStatus();
    }

    private async void SetupTouchHardware_Click(object sender, RoutedEventArgs e)
    {
        BtnSetupTouchHardware.IsEnabled = false;
        try
        {
            var (_, msg) = await _scrollLock.InstallHardwareTouchTasksWithUacAsync();
            TouchHardwareInfoText.Text = msg;
            RefreshOverviewStatus();
        }
        finally
        {
            BtnSetupTouchHardware.IsEnabled = true;
        }
    }

    private void RepairBridge_Click(object sender, RoutedEventArgs e)
        => SetSetupSummary(XournalConfigManager.EnsureBridgeInstalledAndEnabled());

    private async void OpenKeyboard_Click(object sender, RoutedEventArgs e)
        => await _keyboard.OpenFloatingCompactKeyboardAsync();

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
        => await TriggerUpdateCheckAsync();

    private async void InstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_latestUpdateCheck is null) return;
        BtnInstallUpdate.IsEnabled = false;
        BtnCheckUpdates.IsEnabled = false;
        try
        {
            var progress = new Progress<string>(msg => UpdateStatusText.Text = msg);
            var apply = await _updater.DownloadStageAndLaunchUpdaterAsync(_latestUpdateCheck, progress);
            UpdateStatusText.Text = apply.Message;
            if (apply.RequiresRestart)
            {
                await Task.Delay(500);
                Application.Current.Shutdown(0);
            }
        }
        finally
        {
            BtnInstallUpdate.IsEnabled = true;
            BtnCheckUpdates.IsEnabled = true;
        }
    }

    private void OpenRepo_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(AppPaths.GitHubRepoUrl) { UseShellExecute = true }); }
        catch { }
    }

    private static void SelectComboByTag(ComboBox combo, object tagValue)
    {
        for (int i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem ci && Equals(ci.Tag, tagValue))
            {
                combo.SelectedIndex = i;
                return;
            }
        }
        if (combo.Items.Count > 0) combo.SelectedIndex = 0;
    }

    private static void SelectXournalPreset(ComboBox combo, string cmd, string arg1)
    {
        for (int i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem ci && ci.Tag is XournalActionPreset p &&
                string.Equals(p.Command, cmd, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(p.Arg1, arg1 ?? "", StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedIndex = i;
                return;
            }
        }
    }

    private static Color ParseHex(string hex, Color fallback)
    {
        try { return (Color)ColorConverter.ConvertFromString(hex); }
        catch { return fallback; }
    }
}
