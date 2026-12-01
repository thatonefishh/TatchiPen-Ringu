using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using TatchiPenRingu.Core;
using TatchiPenRingu.Input;
using TatchiPenRingu.Models;
using TatchiPenRingu.Native;
using TatchiPenRingu.Services;
using TatchiPenRingu.UI;

namespace TatchiPenRingu.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    [STAThread]
    private static int Main()
    {
        Console.WriteLine("=== TatchiPen Ringu v1.1.0 Comprehensive Automated Test Suite ===");

        // New v1.1.0 HID Raw Input First-Button & Configurable Stylus Trigger Tests
        Run("HID Trigger: First Barrel HoverShortPress opens ring cleanly in Xournal++", TestHidHoverShortPressOpensRing);
        Run("HID Trigger: Tip contact during First Barrel press cancels hover trigger (preserves right-click/writing)", TestHidTipContactCancelsHoverTrigger);
        Run("HID Trigger: Back/Eraser button stays untouched when First Barrel is configured", TestHidBackButtonUntouchedByFirstButton);
        Run("HID Trigger: HoverHold arms timer, fires on hold, cancels on early release or tip contact", TestHidHoverHoldTrigger);
        Run("HID Trigger: HoverDoubleTap opens ring on quick double hover press", TestHidHoverDoubleTapTrigger);
        Run("HID Trigger: BackEraserButton, BothButtons & custom auto-detected FirstButtonHidUsage", TestHidButtonModesAndCustomUsage);
        Run("HID Trigger: Pressing trigger button while ring is open toggles it closed cleanly", TestHidToggleCloseWhenOpen);

        // Mouse & Legacy Double-Right-Click Trigger Tests
        Run("Trigger: Single right-click replays cleanly after timeout", TestSingleRightClickReplay);
        Run("Trigger: Single right-click + move away replays immediately", TestSingleRightClickMoveReplay);
        Run("Trigger: Right-click drag flushes RButtonDown immediately", TestRightClickDragFlush);
        Run("Trigger: Right-click long hold flushes RButtonDown", TestRightClickHoldFlush);
        Run("Trigger: Quick double right-tap opens ring and swallows all events", TestQuickDoubleRightTap);
        Run("Trigger: Legacy hover double-tap-hold barrel + tip touch opens ring with 0ms delay", TestHoverDoubleTapHold);
        Run("Trigger: Single hover barrel press does NOT arm legacy hover trigger", TestHoverSinglePressDoesNotArm);
        Run("Trigger: Non-target app passes right-click through with 0ms delay", TestNonTargetPassThrough);
        Run("Trigger: Second tap too far replays first click cleanly", TestSecondTapOutOfRadius);
        Run("Trigger: 200x rapid trigger stress test leaves zero stuck states", TestRapid200Triggers);

        // Physics, Smart Edge-Flipping Geometry, Gemini & Layout Tests
        Run("Physics: Spring settles smoothly at 60Hz/120Hz/240Hz without divergence", TestSpringPhysicsStability);
        Run("Physics: Magnetic pull clamps strictly & anchor hit-testing has ZERO offset", TestMagneticPullAndAnchorHitTesting);
        Run("Geometry: Main ring & smart edge-flipping sub-menus stay 100% inside screen at all edges/corners (100%-200% DPI)", TestGeometryClampingAndEdgeFlipAllDpis);
        Run("Layout: All 11 main items (including Gemini), icons & sub-items have valid SVG geometry & unique IDs", TestDefaultLayoutIntegrity);
        Run("RingEditor: Save, edit Gemini OpenUrlOrApp & sub-menus, reload, and reset defaults", TestRingLayoutStorePersistence);
        Run("PerApp: XournalOnly, AllowedAppsOnly, and Everywhere activation filtering", TestPerAppActivationRules);
        Run("Shortcuts: Custom shortcut parser validates chords and rejects invalid input", TestCustomShortcutParser);
        Run("XournalConfig: Timestamped backup, atomic XML update & idempotency", TestXournalConfigBackupAndAtomicWrite);
        Run("AutoUpdater: SemVer, GitHub JSON parse (ZIP + Setup.exe), SHA-256 & tamper rejection", TestAutoUpdaterLogic);
        Run("AutoUpdater: Live rollback script automatically restores backup on failed healthcheck", TestAutoUpdaterLiveRollback);
        Run("UI: ActionRingWindow (center + edge flips) & 5-tab dark MainWindow render cleanly", TestWpfWindowsInstantiateAndRender);

        Console.WriteLine();
        Console.WriteLine($"RESULT: {_passed} passed, {_failed} failed.");
        return _failed == 0 ? 0 : 1;
    }

    private static void Run(string name, Action test)
    {
        try
        {
            test();
            _passed++;
            Console.WriteLine($"  [PASS] {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"  [FAIL] {name}: {ex.Message}");
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static HidPenSnapshot MakeSnap(long ms, bool inRange = true, bool tip = false, bool b1 = false, bool b2 = false, bool eraser = false, bool invert = false, ushort[]? extra = null)
    {
        var usages = new List<ushort>();
        if (inRange) usages.Add(Win32.HID_USAGE_IN_RANGE);
        if (tip) usages.Add(Win32.HID_USAGE_TIP_SWITCH);
        if (b1) usages.Add(Win32.HID_USAGE_BARREL_SWITCH);
        if (b2) usages.Add(Win32.HID_USAGE_SECONDARY_BARREL);
        if (eraser) usages.Add(Win32.HID_USAGE_ERASER);
        if (invert) usages.Add(Win32.HID_USAGE_INVERT);
        if (extra is not null) usages.AddRange(extra);
        return new HidPenSnapshot(inRange, tip, b1, b2, eraser, invert, usages.ToArray(), ms);
    }

    private static void TestHidHoverShortPressOpensRing()
    {
        var eng = new StylusTriggerEngine();
        Assert(eng.TriggerButton == StylusTriggerButton.FirstBarrelButton, "Default button must be FirstBarrelButton");
        Assert(eng.TriggerGesture == StylusTriggerGesture.HoverShortPress, "Default gesture must be HoverShortPress");

        var s0 = MakeSnap(1000, inRange: true);
        Assert(eng.OnHidPenSnapshot(in s0, true, false).Kind == HidTriggerActionKind.None, "Hover idle");
        var s1 = MakeSnap(1030, inRange: true, b1: true);
        Assert(eng.OnHidPenSnapshot(in s1, true, false).Kind == HidTriggerActionKind.None, "Press arms");
        var s2 = MakeSnap(1150, inRange: true, b1: false);
        var dec = eng.OnHidPenSnapshot(in s2, true, false);
        Assert(dec.Kind == HidTriggerActionKind.OpenRing, $"Release within 420ms must open ring, got {dec.Kind}");

        // Non-target app must NOT open
        var s3 = MakeSnap(1600, inRange: true, b1: true);
        var s4 = MakeSnap(1690, inRange: true, b1: false);
        Assert(eng.OnHidPenSnapshot(in s3, false, false).Kind == HidTriggerActionKind.None, "Non-target press ignored");
        Assert(eng.OnHidPenSnapshot(in s4, false, false).Kind == HidTriggerActionKind.None, "Non-target release ignored");
    }

    private static void TestHidTipContactCancelsHoverTrigger()
    {
        var eng = new StylusTriggerEngine();
        var s1 = MakeSnap(1000, inRange: true, b1: true);
        var s2 = MakeSnap(1050, inRange: true, tip: true, b1: true); // user touched screen for right-click / lasso
        var s3 = MakeSnap(1140, inRange: true, tip: false, b1: false);

        Assert(eng.OnHidPenSnapshot(in s1, true, false).Kind == HidTriggerActionKind.None, "Press");
        Assert(eng.OnHidPenSnapshot(in s2, true, false).Kind == HidTriggerActionKind.None, "Tip touches");
        Assert(eng.OnHidPenSnapshot(in s3, true, false).Kind == HidTriggerActionKind.None, "Tip contact during press must cancel hover trigger");
    }

    private static void TestHidBackButtonUntouchedByFirstButton()
    {
        var eng = new StylusTriggerEngine();
        var s1 = MakeSnap(1000, inRange: true, eraser: true, invert: true);
        var s2 = MakeSnap(1120, inRange: true, eraser: false, invert: false);
        Assert(eng.OnHidPenSnapshot(in s1, true, false).Kind == HidTriggerActionKind.None, "Back/eraser press ignored");
        Assert(eng.OnHidPenSnapshot(in s2, true, false).Kind == HidTriggerActionKind.None, "Back/eraser release ignored");
    }

    private static void TestHidHoverHoldTrigger()
    {
        var eng = new StylusTriggerEngine
        {
            TriggerGesture = StylusTriggerGesture.HoverHold,
            HoldTriggerMs = 200
        };

        var p1 = MakeSnap(1000, inRange: true, b1: true);
        var arm = eng.OnHidPenSnapshot(in p1, true, false);
        Assert(arm.Kind == HidTriggerActionKind.ArmHoldTimer && arm.DeferMs == 200, "Must arm hold timer");

        // Early release cancels
        var r1 = MakeSnap(1100, inRange: true, b1: false);
        Assert(eng.OnHidPenSnapshot(in r1, true, false).Kind == HidTriggerActionKind.CancelHoldTimer, "Early release cancels hold");
        Assert(eng.OnHidHoldTimerElapsed(1250, true, false).Kind == HidTriggerActionKind.None, "Cancelled hold must not fire");

        // Clean hold fires on timer elapsed
        var p2 = MakeSnap(1500, inRange: true, b1: true);
        Assert(eng.OnHidPenSnapshot(in p2, true, false).Kind == HidTriggerActionKind.ArmHoldTimer, "Arm hold 2");
        Assert(eng.OnHidHoldTimerElapsed(1710, true, false).Kind == HidTriggerActionKind.OpenRing, "Hold timer opens ring");
        var r2 = MakeSnap(1800, inRange: true, b1: false);
        eng.OnHidPenSnapshot(in r2, true, false);

        // Tip touch cancels hold
        var p3 = MakeSnap(2300, inRange: true, b1: true);
        var tip = MakeSnap(2360, inRange: true, tip: true, b1: true);
        Assert(eng.OnHidPenSnapshot(in p3, true, false).Kind == HidTriggerActionKind.ArmHoldTimer, "Arm hold 3");
        Assert(eng.OnHidPenSnapshot(in tip, true, false).Kind == HidTriggerActionKind.CancelHoldTimer, "Tip cancels hold");
        Assert(eng.OnHidHoldTimerElapsed(2600, true, false).Kind == HidTriggerActionKind.None, "Tip-cancelled hold must not fire");
    }

    private static void TestHidHoverDoubleTapTrigger()
    {
        var eng = new StylusTriggerEngine
        {
            TriggerGesture = StylusTriggerGesture.HoverDoubleTap,
            HoverDoubleTapWindowMs = 450
        };

        var t1 = MakeSnap(1000, inRange: true, b1: true);
        var r1 = MakeSnap(1070, inRange: true, b1: false);
        var t2 = MakeSnap(1210, inRange: true, b1: true);

        Assert(eng.OnHidPenSnapshot(in t1, true, false).Kind == HidTriggerActionKind.None, "Tap 1 down");
        Assert(eng.OnHidPenSnapshot(in r1, true, false).Kind == HidTriggerActionKind.None, "Tap 1 up");
        Assert(eng.OnHidPenSnapshot(in t2, true, false).Kind == HidTriggerActionKind.OpenRing, "Tap 2 opens ring");
    }

    private static void TestHidButtonModesAndCustomUsage()
    {
        // BackEraserButton
        var backEng = new StylusTriggerEngine { TriggerButton = StylusTriggerButton.BackEraserButton };
        var bDown = MakeSnap(1000, inRange: true, eraser: true);
        var bUp = MakeSnap(1100, inRange: true, eraser: false);
        backEng.OnHidPenSnapshot(in bDown, true, false);
        Assert(backEng.OnHidPenSnapshot(in bUp, true, false).Kind == HidTriggerActionKind.OpenRing, "BackEraserButton opens ring");

        // BothButtons
        var bothEng = new StylusTriggerEngine { TriggerButton = StylusTriggerButton.BothButtons };
        var oneOnly = MakeSnap(1000, inRange: true, b1: true);
        var oneUp = MakeSnap(1100, inRange: true, b1: false);
        bothEng.OnHidPenSnapshot(in oneOnly, true, false);
        Assert(bothEng.OnHidPenSnapshot(in oneUp, true, false).Kind == HidTriggerActionKind.None, "Single button must not trigger BothButtons");
        var bothDown = MakeSnap(1500, inRange: true, b1: true, eraser: true);
        var bothUp = MakeSnap(1620, inRange: true, b1: false, eraser: false);
        bothEng.OnHidPenSnapshot(in bothDown, true, false);
        Assert(bothEng.OnHidPenSnapshot(in bothUp, true, false).Kind == HidTriggerActionKind.OpenRing, "BothButtons opens ring");

        // Custom auto-detected HID usage (e.g. 0x5A SecondaryBarrelSwitch as First Button)
        var customEng = new StylusTriggerEngine
        {
            TriggerButton = StylusTriggerButton.FirstBarrelButton,
            FirstButtonHidUsage = Win32.HID_USAGE_SECONDARY_BARREL
        };
        var cDown = MakeSnap(1000, inRange: true, b2: true);
        var cUp = MakeSnap(1120, inRange: true, b2: false);
        customEng.OnHidPenSnapshot(in cDown, true, false);
        Assert(customEng.OnHidPenSnapshot(in cUp, true, false).Kind == HidTriggerActionKind.OpenRing, "Custom FirstButtonHidUsage opens ring");
    }

    private static void TestHidToggleCloseWhenOpen()
    {
        var eng = new StylusTriggerEngine();
        var s1 = MakeSnap(1000, inRange: true, b1: true);
        var s2 = MakeSnap(1100, inRange: true, b1: false);
        Assert(eng.OnHidPenSnapshot(in s1, true, false).Kind == HidTriggerActionKind.None, "Open press");
        Assert(eng.OnHidPenSnapshot(in s2, true, false).Kind == HidTriggerActionKind.OpenRing, "Ring opens");

        // Quick tap after post-open debounce closes ring cleanly
        var s3 = MakeSnap(1500, inRange: true, b1: true);
        var s4 = MakeSnap(1590, inRange: true, b1: false);
        Assert(eng.OnHidPenSnapshot(in s3, true, ringCurrentlyOpen: true).Kind == HidTriggerActionKind.None, "Close press");
        Assert(eng.OnHidPenSnapshot(in s4, true, ringCurrentlyOpen: true).Kind == HidTriggerActionKind.ToggleCloseRing, "Close release toggles ring off");
    }

    private static void TestSingleRightClickReplay()
    {
        var eng = new StylusTriggerEngine { TriggerGesture = StylusTriggerGesture.DoubleRightClick };
        Assert(eng.OnRightDown(500, 400, true, 1000).Kind == TriggerDecisionKind.ConsumeAndDeferHold, "First down deferred");
        Assert(eng.OnRightUp(500, 400, 1060).Kind == TriggerDecisionKind.ConsumeAndDeferSecondTap, "First up deferred");
        var t1 = eng.OnDeferTimerElapsed(1320);
        Assert(t1.Kind == TriggerDecisionKind.ReplayPendingSingleRightClick && t1.X == 500 && t1.Y == 400, "Must replay single right-click");
        Assert(eng.IsIdle, "Must return to Idle");
    }

    private static void TestSingleRightClickMoveReplay()
    {
        var eng = new StylusTriggerEngine { TriggerGesture = StylusTriggerGesture.DoubleRightClick };
        eng.OnRightDown(500, 400, true, 1000);
        eng.OnRightUp(500, 400, 1050);
        var m = eng.OnPointerMove(560, 400, 1080);
        Assert(m.Kind == TriggerDecisionKind.ReplayPendingSingleRightClick && eng.IsIdle, "Move away replays single click immediately");
    }

    private static void TestRightClickDragFlush()
    {
        var eng = new StylusTriggerEngine { TriggerGesture = StylusTriggerGesture.DoubleRightClick };
        eng.OnRightDown(300, 300, true, 1000);
        var m = eng.OnPointerMove(320, 300, 1040);
        Assert(m.Kind == TriggerDecisionKind.FlushPendingRightDown && eng.IsIdle, "Drag flushes RButtonDown");
    }

    private static void TestRightClickHoldFlush()
    {
        var eng = new StylusTriggerEngine { TriggerGesture = StylusTriggerGesture.DoubleRightClick };
        eng.OnRightDown(300, 300, true, 1000);
        var t = eng.OnDeferTimerElapsed(1220);
        Assert(t.Kind == TriggerDecisionKind.FlushPendingRightDown && eng.IsIdle, "Hold flushes RButtonDown");
    }

    private static void TestQuickDoubleRightTap()
    {
        var eng = new StylusTriggerEngine { TriggerGesture = StylusTriggerGesture.DoubleRightClick };
        Assert(eng.OnRightDown(600, 500, true, 1000).Kind == TriggerDecisionKind.ConsumeAndDeferHold, "Down 1 consumed");
        Assert(eng.OnRightUp(602, 501, 1060).Kind == TriggerDecisionKind.ConsumeAndDeferSecondTap, "Up 1 consumed");
        Assert(eng.OnRightDown(605, 504, true, 1180).Kind == TriggerDecisionKind.ConsumeAndOpenRing, "Down 2 opens ring");
        Assert(eng.OnRightUp(605, 504, 1260).Kind == TriggerDecisionKind.ConsumeOnly && eng.IsIdle, "Up 2 consumed cleanly");
    }

    private static void TestHoverDoubleTapHold()
    {
        var eng = new StylusTriggerEngine { TriggerGesture = StylusTriggerGesture.DoubleRightClick };
        eng.OnHidPenReport(true, false, false, 1000);
        eng.OnHidPenReport(true, false, true, 1020);
        eng.OnHidPenReport(true, false, false, 1090);
        eng.OnHidPenReport(true, false, true, 1180);
        Assert(eng.IsHoverArmed, "Hover double-tap-hold must arm in legacy DoubleRightClick mode");

        var d = eng.OnRightDown(800, 450, true, 1250);
        Assert(d.Kind == TriggerDecisionKind.ConsumeAndOpenRing && d.Reason == "hover_double_tap_hold" && !eng.IsHoverArmed, "Tip touch opens immediately");
        Assert(eng.OnRightUp(800, 450, 1320).Kind == TriggerDecisionKind.ConsumeOnly && eng.IsIdle, "Up consumed cleanly");
    }

    private static void TestHoverSinglePressDoesNotArm()
    {
        var eng = new StylusTriggerEngine { TriggerGesture = StylusTriggerGesture.DoubleRightClick };
        eng.OnHidPenReport(true, false, true, 1000);
        Assert(!eng.IsHoverArmed, "Single hover press must NOT arm");
    }

    private static void TestNonTargetPassThrough()
    {
        var eng = new StylusTriggerEngine { TriggerGesture = StylusTriggerGesture.DoubleRightClick };
        Assert(eng.OnRightDown(200, 200, false, 1000).Kind == TriggerDecisionKind.PassThrough, "Non-target passes through");
        Assert(eng.OnRightUp(200, 200, 1050).Kind == TriggerDecisionKind.PassThrough, "Non-target up passes through");
    }

    private static void TestSecondTapOutOfRadius()
    {
        var eng = new StylusTriggerEngine { TriggerGesture = StylusTriggerGesture.DoubleRightClick };
        eng.OnRightDown(100, 100, true, 1000);
        eng.OnRightUp(100, 100, 1050);
        Assert(eng.OnRightDown(300, 300, true, 1150).Kind == TriggerDecisionKind.ReplayPendingSingleRightClick && eng.IsIdle, "Far second tap replays first click");
    }

    private static void TestRapid200Triggers()
    {
        var eng = new StylusTriggerEngine();
        long t = 5000;
        for (int i = 0; i < 200; i++)
        {
            var d = MakeSnap(t, inRange: true, b1: true);
            var u = MakeSnap(t + 65, inRange: true, b1: false);
            Assert(eng.OnHidPenSnapshot(in d, true, false).Kind == HidTriggerActionKind.None, $"Iter {i} down");
            Assert(eng.OnHidPenSnapshot(in u, true, false).Kind == HidTriggerActionKind.OpenRing, $"Iter {i} up opens");
            t += 400;
        }
    }

    private static void TestSpringPhysicsStability()
    {
        foreach (double hz in new[] { 60.0, 120.0, 240.0 })
        {
            var s = new Spring1D(0.60) { Velocity = 2.8 };
            double dt = 1.0 / hz;
            double maxSeen = 0;
            for (int f = 0; f < (int)(hz * 0.8); f++)
            {
                s.Step(1.0, stiffness: 460, damping: 25, dt);
                maxSeen = Math.Max(maxSeen, s.Value);
                Assert(!double.IsNaN(s.Value) && !double.IsInfinity(s.Value), $"Spring diverged at {hz}Hz");
            }
            Assert(maxSeen > 1.01 && maxSeen < 1.15, $"Expected subtle elastic overshoot at {hz}Hz, got {maxSeen:F3}");
            Assert(Math.Abs(s.Value - 1.0) < 0.01, $"Spring should settle at 1.0 at {hz}Hz, got {s.Value:F4}");
        }
    }

    private static void TestMagneticPullAndAnchorHitTesting()
    {
        var (ox, oy) = RingHitTester.ComputeMagneticPull(500, 500, 100, 100, strength: 1.0, maxPullDip: 5.5);
        double mag = double.Hypot(ox, oy);
        Assert(mag <= 5.501, $"Magnetic pull exceeded clamp: {mag}");

        var mains = new List<(double X, double Y)> { (200, 100), (300, 200) };
        var subs = new List<(double X, double Y)> { (200, 35) };

        var hitSub = RingHitTester.HitTest(202, 37, 200, 200, 26, mains, 32, subs, 24);
        Assert(hitSub.Kind == RingHitTester.HitKind.SubBubble && hitSub.Index == 0, "Sub anchor priority failed");

        var hitMain = RingHitTester.HitTest(215, 110, 200, 200, 26, mains, 32, subs, 24);
        Assert(hitMain.Kind == RingHitTester.HitKind.MainBubble && hitMain.Index == 0, "Main anchor hit failed");

        var hitCenter = RingHitTester.HitTest(205, 205, 200, 200, 26, mains, 32, subs, 24);
        Assert(hitCenter.Kind == RingHitTester.HitKind.CenterClose, "Center anchor hit failed");
    }

    private static void TestGeometryClampingAndEdgeFlipAllDpis()
    {
        double[] dpis = [1.0, 1.25, 1.5, 1.75, 2.0];
        var items = DefaultRingLayout.CreateDefaultItems();

        foreach (var scale in dpis)
        {
            double workW = 1920.0 / scale;
            double workH = 1152.0 / scale;
            (double x, double y)[] probes =
            [
                (0, 0), (workW / 2, 0), (workW, 0),
                (0, workH / 2), (workW / 2, workH / 2), (workW, workH / 2),
                (0, workH), (workW / 2, workH), (workW, workH)
            ];

            foreach (var (tx, ty) in probes)
            {
                var c = RingGeometry.ClampRingCenter(tx, ty, 0, 0, workW, workH);
                var mainCenters = new List<RingGeometry.Point2D>(items.Count);
                for (int i = 0; i < items.Count; i++)
                {
                    var p = RingGeometry.GetMainSlotCenter(c.X, c.Y, i, items.Count);
                    mainCenters.Add(p);
                    double halfMain = RingGeometry.MainBubbleSize / 2.0;
                    Assert(p.X - halfMain >= -0.5 && p.X + halfMain <= workW + 0.5, $"Main X clipped at {scale}");
                    Assert(p.Y - halfMain >= -0.5 && p.Y + halfMain <= workH + 0.5, $"Main Y clipped at {scale}");
                }

                for (int i = 0; i < items.Count; i++)
                {
                    if (items[i].SubItems.Count > 0)
                    {
                        var p = mainCenters[i];
                        var subs = RingGeometry.GetSubRingCenters(c.X, c.Y, p.X, p.Y, items[i].SubItems.Count, 0, 0, workW, workH, 1.0, mainCenters);
                        double halfSub = RingGeometry.SubBubbleSize / 2.0;
                        foreach (var sp in subs)
                        {
                            Assert(sp.X - halfSub >= -0.5 && sp.X + halfSub <= workW + 0.5, $"Sub X clipped at DPI={scale} probe=({tx},{ty}) item={items[i].Id}");
                            Assert(sp.Y - halfSub >= -0.5 && sp.Y + halfSub <= workH + 0.5, $"Sub Y clipped at DPI={scale} probe=({tx},{ty}) item={items[i].Id}");
                        }
                    }
                }
            }
        }

        // Verify top-edge Pen sub-ring specifically rotates/flips away from top edge instead of stacking/squishing onto Y=minBound
        var topCenter = RingGeometry.ClampRingCenter(640, 20, 0, 0, 1280, 768);
        var topMains = Enumerable.Range(0, items.Count).Select(i => RingGeometry.GetMainSlotCenter(topCenter.X, topCenter.Y, i, items.Count)).ToList();
        var topPenSubs = RingGeometry.GetSubRingCenters(topCenter.X, topCenter.Y, topMains[0].X, topMains[0].Y, items[0].SubItems.Count, 0, 0, 1280, 768, 1.0, topMains);
        double avgSubY = topPenSubs.Average(p => p.Y);
        Assert(avgSubY > topMains[0].Y - 10.0, $"Top-edge Pen sub-ring should fan sideways/inward below top edge, got avgY={avgSubY:F1} vs parentY={topMains[0].Y:F1}");
    }

    private static void TestDefaultLayoutIntegrity()
    {
        var items = DefaultRingLayout.CreateDefaultItems();
        Assert(items.Count == 11, $"Expected 11 main slots (including Gemini), got {items.Count}");

        var gemini = items.FirstOrDefault(i => i.Id == "gemini");
        Assert(gemini is not null, "Gemini slice must exist in default layout");
        Assert(gemini!.DirectAction.Kind == RingActionKind.OpenUrlOrApp, "Gemini must use OpenUrlOrApp action");
        Assert(gemini.DirectAction.UrlOrApp == "https://gemini.google.com", "Gemini URL mismatch");
        Assert(gemini.IconKey == "gemini", "Gemini icon key mismatch");

        foreach (var ic in IconLibrary.All)
        {
            Assert(Geometry.Parse(ic.PathData) is not null, $"Invalid icon library geometry: {ic.Key}");
        }

        var ids = new HashSet<string>();
        foreach (var item in items)
        {
            Assert(ids.Add(item.Id), $"Duplicate main ID: {item.Id}");
            Assert(Geometry.Parse(item.ResolveIconPath()) is not null, $"Invalid main SVG path for {item.Id}");
            foreach (var sub in item.SubItems)
            {
                Assert(ids.Add(sub.Id), $"Duplicate sub ID: {sub.Id}");
                var sp = sub.ResolveIconPath();
                if (!string.IsNullOrEmpty(sp))
                    Assert(Geometry.Parse(sp) is not null, $"Invalid sub SVG path for {sub.Id}");
            }
        }
    }

    private static void TestRingLayoutStorePersistence()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ring_layout_test_{Guid.NewGuid():N}.json");
        try
        {
            var items = DefaultRingLayout.CreateDefaultItems();
            items[0].Label = "Custom Pen";
            var gemini = items.First(i => i.Id == "gemini");
            gemini.DirectAction.UrlOrApp = "https://gemini.google.com/app";
            gemini.DirectAction.WindowMatch = "Google Gemini";
            items[0].SubItems.Add(new RingSubItem
            {
                Id = "custom_sub_shortcut",
                Label = "Quick Save",
                IconKey = "bolt",
                Action = new RingAction { Kind = RingActionKind.CustomShortcut, Shortcut = "Ctrl+S" }
            });
            RingLayoutStore.Save(items, path);

            var reloaded = RingLayoutStore.Load(path);
            Assert(reloaded[0].Label == "Custom Pen", "Edited label must persist");
            var reloadedGemini = reloaded.First(i => i.Id == "gemini");
            Assert(reloadedGemini.DirectAction.UrlOrApp == "https://gemini.google.com/app" && reloadedGemini.DirectAction.WindowMatch == "Google Gemini", "Edited Gemini OpenUrlOrApp must persist");
            Assert(reloaded[0].SubItems.Any(s => s.Id == "custom_sub_shortcut" && s.Action.Shortcut == "Ctrl+S"), "Custom sub-menu item must persist");

            var reset = RingLayoutStore.ResetToDefaults(path);
            Assert(reset[0].Label == "Pen" && reset.Count == 11, "Reset must restore all 11 defaults");
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static void TestPerAppActivationRules()
    {
        var s = new AppSettings { ActivationMode = AppActivationMode.XournalOnly };
        Assert(s.IsProcessAllowed("xournalpp"), "XournalOnly allows xournalpp");
        Assert(!s.IsProcessAllowed("msedge"), "XournalOnly blocks msedge");

        s.ActivationMode = AppActivationMode.AllowedAppsOnly;
        s.AllowedProcessNames = ["xournalpp", "ONENOTE.exe"];
        Assert(s.IsProcessAllowed("onenote"), "AllowedAppsOnly normalizes .exe and case");
        Assert(!s.IsProcessAllowed("chrome"), "AllowedAppsOnly blocks unlisted app");

        s.ActivationMode = AppActivationMode.Everywhere;
        Assert(s.IsProcessAllowed("notepad"), "Everywhere allows any app");
    }

    private static void TestCustomShortcutParser()
    {
        Assert(KeyboardSender.TryParseShortcut("Ctrl+Shift+S", out var p1) && p1.Ctrl && p1.Shift && !p1.Alt && p1.Key == 'S', "Ctrl+Shift+S parse");
        Assert(KeyboardSender.TryParseShortcut("Win+V", out var p2) && p2.Win && p2.Key == 'V', "Win+V parse");
        Assert(KeyboardSender.TryParseShortcut("Alt+F4", out var p3) && p3.Alt && p3.Key == Win32.VK_F1 + 3, "Alt+F4 parse");
        Assert(!KeyboardSender.TryParseShortcut("Ctrl+Shift+", out _), "Trailing plus must fail");
        Assert(!KeyboardSender.TryParseShortcut("InvalidKeyXYZ", out _), "Unknown key must fail");
    }

    private static void TestXournalConfigBackupAndAtomicWrite()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "TatchiPenConfigTest_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempRoot);
        try
        {
            var settingsPath = Path.Combine(tempRoot, "settings.xml");
            var pluginsDir = Path.Combine(tempRoot, "plugins");
            var backupsDir = Path.Combine(tempRoot, "backups");

            File.WriteAllText(settingsPath, """
                <?xml version="1.0" encoding="UTF-8"?>
                <!--Test comment preserved-->
                <settings>
                  <property name="pluginEnabled" value="ColorCycle"/>
                  <property name="pluginDisabled" value="TatchiPenRinguBridge,OtherDisabled"/>
                  <property name="selectedToolbar" value="Portrait"/>
                </settings>
                """);

            var res1 = XournalConfigManager.EnsureBridgeInstalledAndEnabled(settingsPath, pluginsDir, backupsDir);
            Assert(res1.Success && res1.ConfigUpdated && res1.PluginInstalled, $"First setup failed: {res1.Message}");
            Assert(!string.IsNullOrEmpty(res1.BackupPath) && File.Exists(res1.BackupPath), "Timestamped backup file must exist");
            Assert(File.Exists(Path.Combine(pluginsDir, "TatchiPenRinguBridge", "plugin.ini")), "plugin.ini must be deployed");
            Assert(File.Exists(Path.Combine(pluginsDir, "TatchiPenRinguBridge", "main.lua")), "main.lua must be deployed");

            var doc = XDocument.Load(settingsPath);
            var enabled = doc.Root!.Elements("property").First(e => (string?)e.Attribute("name") == "pluginEnabled").Attribute("value")!.Value;
            var disabled = doc.Root!.Elements("property").First(e => (string?)e.Attribute("name") == "pluginDisabled").Attribute("value")!.Value;
            Assert(enabled == "ColorCycle,TatchiPenRinguBridge", $"Expected ColorCycle,TatchiPenRinguBridge; got {enabled}");
            Assert(disabled == "OtherDisabled", $"Unexpected pluginDisabled: {disabled}");

            var res2 = XournalConfigManager.EnsureBridgeInstalledAndEnabled(settingsPath, pluginsDir, backupsDir);
            Assert(res2.Success && !res2.ConfigUpdated, "Second setup call must be idempotent");
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    private static void TestAutoUpdaterLogic()
    {
        Assert(AutoUpdateService.IsNewerVersion("v1.1.0", "1.0.0"), "1.1.0 > 1.0.0");
        Assert(!AutoUpdateService.IsNewerVersion("1.1.0", "1.1.0"), "1.1.0 == 1.1.0");

        string sampleJson = """
            {
              "tag_name": "v1.2.0",
              "body": "Improvements",
              "html_url": "https://github.com/thatonefishh/TatchiPen-Ringu/releases/tag/v1.2.0",
              "assets": [
                { "name": "TatchiPenRingu-v1.2.0-win-x64.zip", "browser_download_url": "https://example.com/TatchiPenRingu-v1.2.0-win-x64.zip" },
                { "name": "TatchiPenRingu-Setup-v1.2.0.exe", "browser_download_url": "https://example.com/TatchiPenRingu-Setup-v1.2.0.exe" },
                { "name": "checksums.sha256", "browser_download_url": "https://example.com/checksums.sha256" }
              ]
            }
            """;

        var parsed = AutoUpdateService.ParseGitHubReleaseJson(sampleJson, "1.1.0");
        Assert(parsed.Success && parsed.UpdateAvailable, "Should detect v1.2.0 update");
        Assert(parsed.DownloadUrl!.EndsWith(".zip"), "Should detect zip asset");
        Assert(parsed.InstallerUrl!.EndsWith("Setup-v1.2.0.exe"), "Should detect Setup.exe asset");

        var tmpFile = Path.GetTempFileName();
        try
        {
            File.WriteAllText(tmpFile, "tatchipen-ringu-payload");
            var sha = AutoUpdateService.ComputeSha256Hex(tmpFile);
            string manifest = $"{sha}  TatchiPenRingu-v1.2.0-win-x64.zip\n";
            Assert(AutoUpdateService.VerifyChecksumManifest(manifest, "TatchiPenRingu-v1.2.0-win-x64.zip", sha), "Valid SHA-256 passes");
            Assert(!AutoUpdateService.VerifyChecksumManifest(manifest, "TatchiPenRingu-v1.2.0-win-x64.zip", new string('0', 64)), "Tampered SHA-256 fails");
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    private static void TestAutoUpdaterLiveRollback()
    {
        var root = Path.Combine(Path.GetTempPath(), "TatchiPenRollbackTest_" + Guid.NewGuid().ToString("N")[..8]);
        var installDir = Path.Combine(root, "install");
        var stagedDir = Path.Combine(root, "staged");
        var backupDir = Path.Combine(root, "backup");
        var scriptPath = Path.Combine(root, "apply_update.ps1");

        Directory.CreateDirectory(installDir);
        Directory.CreateDirectory(stagedDir);

        try
        {
            File.WriteAllText(Path.Combine(installDir, "TatchiPenRingu.exe"), "GOOD_VERSION_1_1_0");
            File.WriteAllText(Path.Combine(stagedDir, "TatchiPenRingu.exe"), "CORRUPT_BROKEN_BINARY");

            AutoUpdateService.WriteAtomicSwapWithRollbackScript(scriptPath, currentPid: 0, stagedDir, installDir, backupDir, relaunchAfterSwap: false);

            var psi = new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi)!;
            proc.WaitForExit(10_000);

            string restored = File.ReadAllText(Path.Combine(installDir, "TatchiPenRingu.exe"));
            Assert(restored == "GOOD_VERSION_1_1_0", $"Rollback failed! Expected GOOD_VERSION_1_1_0, got: {restored}");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static void TestWpfWindowsInstantiateAndRender()
    {
        var settings = new AppSettings();
        var items = DefaultRingLayout.CreateDefaultItems();
        var bridge = new XournalBridgeService();
        var kb = new TouchKeyboardService();
        var updater = new AutoUpdateService();
        var hook = new InputHookService(System.Windows.Threading.Dispatcher.CurrentDispatcher, settings);
        var scrollLock = new ScrollZoomLockService(settings, hook);

        var snapDir = Environment.GetEnvironmentVariable("TATCHIPEN_RENDER_DIR");
        if (!string.IsNullOrWhiteSpace(snapDir))
            Directory.CreateDirectory(snapDir);

        // 1. Instantiate 5-tab dark MainWindow & verify all tabs render cleanly
        var mainWin = new MainWindow(settings, items, hook, bridge, scrollLock, kb, updater);
        mainWin.Width = 990;
        mainWin.Height = 730;
        if (!string.IsNullOrWhiteSpace(snapDir))
        {
            mainWin.ShowActivated = false;
            mainWin.Left = -32000;
            mainWin.Top = -32000;
            mainWin.Show();
            for (int t = 0; t < 5; t++)
            {
                mainWin.SelectTab(t);
                mainWin.UpdateLayout();
                RenderFrameworkElementToPng(mainWin, Path.Combine(snapDir, $"main_tab_{t}.png"), 990, 730);
            }
        }
        else
        {
            for (int t = 0; t < 5; t++) mainWin.SelectTab(t);
        }
        mainWin.AllowClose();
        mainWin.Close();

        // 2. Render ActionRingWindow in center AND near top edge / top-right corner to verify smart edge-flipping sub-menus
        var ringWin = new ActionRingWindow(settings, items);
        var state = new XournalState { Tool = "pen", PenColor = 0xff0000, PenSize = "medium", PageBg = "lined", BridgeResponded = true };

        ringWin.ShowAtScreenPoint(960, 580, state, scrollZoomLocked: false);
        ringWin.ForceOpenSubRingForPreview(0); // Pen sub-ring
        ringWin.UpdateLayout();
        if (!string.IsNullOrWhiteSpace(snapDir))
            RenderRingCropToPng(ringWin, Path.Combine(snapDir, "ring_center_pen.png"), ringWin.RingCenterX - 360, ringWin.RingCenterY - 360, 720, 720);

        ringWin.ShowAtScreenPoint(960, 30, state, scrollZoomLocked: false);
        ringWin.ForceOpenSubRingForPreview(0); // Top-edge Pen sub-ring -> must flip cleanly sideways/inward!
        ringWin.UpdateLayout();
        if (!string.IsNullOrWhiteSpace(snapDir))
            RenderRingCropToPng(ringWin, Path.Combine(snapDir, "ring_top_edge_pen.png"), ringWin.RingCenterX - 360, 0, 720, 560);

        ringWin.ShowAtScreenPoint(1900, 30, state, scrollZoomLocked: false);
        ringWin.ForceOpenSubRingForPreview(2); // Top-right corner Rulers & Shapes -> must stay strictly on-screen!
        ringWin.UpdateLayout();
        if (!string.IsNullOrWhiteSpace(snapDir))
            RenderRingCropToPng(ringWin, Path.Combine(snapDir, "ring_corner_tr.png"), Math.Max(0, ringWin.Width - 640), 0, 640, 560);

        ringWin.HideRing("test_done", immediate: true);
        ringWin.Close();
        hook.Dispose();
    }

    private static void RenderFrameworkElementToPng(FrameworkElement el, string outPath, int width, int height)
    {
        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(11, 14, 20)), null, new Rect(0, 0, width, height));
            var vb = new VisualBrush(el) { Stretch = Stretch.None };
            dc.DrawRectangle(vb, null, new Rect(0, 0, width, height));
        }
        rtb.Render(dv);
        SavePng(rtb, outPath);
    }

    private static void RenderRingCropToPng(ActionRingWindow ringWin, string outPath, double vx, double vy, int w, int h)
    {
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            // Light lined-notebook backdrop so dark frosted glass contrast + edge boundaries are super easy to inspect
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(245, 247, 250)), null, new Rect(0, 0, w, h));
            var vb = new VisualBrush(ringWin.RingVisualRoot)
            {
                Stretch = Stretch.None,
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(vx, vy, w, h)
            };
            dc.DrawRectangle(vb, null, new Rect(0, 0, w, h));
        }
        rtb.Render(dv);
        SavePng(rtb, outPath);
    }

    private static void SavePng(RenderTargetBitmap rtb, string outPath)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(outPath);
        enc.Save(fs);
    }
}
