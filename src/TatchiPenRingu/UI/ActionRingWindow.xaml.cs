using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using TatchiPenRingu.Core;
using TatchiPenRingu.Models;
using TatchiPenRingu.Native;
using TatchiPenRingu.Services;

namespace TatchiPenRingu.UI;

/// <summary>
/// Logitech Actions Ring-inspired floating dark frosted-glass radial overlay.
/// Features 60fps+ elastic spring open/close, smooth hover scaling with subtle stylus magnetic pull,
/// fluid sub-menu fan-out AND collapse animations, smart edge-flipping sub-menus, zero neon glow/trails,
/// and 100% immutable anchor-based hit-testing.
/// </summary>
public partial class ActionRingWindow : Window
{
    private readonly AppSettings _settings;
    private List<RingMainItem> _items;
    private readonly DispatcherTimer _subRingHoverTimer;
    private readonly List<MainBubbleNode> _mainNodes = [];
    private readonly List<SubBubbleNode> _subNodes = [];
    private readonly List<SubBubbleNode> _exitingSubNodes = [];
    private readonly Stopwatch _frameClock = new();

    private Border? _centerHub;
    private ScaleTransform _centerHubScale = new(1, 1);
    private TranslateTransform _centerHubPull = new(0, 0);
    private Spring1D _centerScaleSpring = new(1);
    private Spring1D _centerPullXSpring = new(0);
    private Spring1D _centerPullYSpring = new(0);

    private ScaleTransform _ringRootScale = new(1, 1);
    private Spring1D _ringOpenSpring = new(0.62);
    private Spring1D _ringOpacitySpring = new(0.0);

    private double _centerX;
    private double _centerY;
    private double _workWidth;
    private double _workHeight;
    private double _activeScale = 1.0;

    private int _openSubParentIndex = -1;
    private int _pendingSubParentIndex = -1;
    private RingHitTester.HitResult _currentHit = new(RingHitTester.HitKind.None, -1);
    private Point _lastPointer;
    private bool _hasPointer;
    private bool _pointerDownOnOverlay;
    private RingHitTester.HitResult _pointerDownHit = new(RingHitTester.HitKind.None, -1);

    private long _openedAtMs;
    private long _lastFrameTicks;
    private bool _isOpen;
    private bool _isClosingAnimation;
    private bool _isRenderingHooked;
    private string _pendingCloseReason = "";
    private bool _scrollZoomLocked;
    private XournalState _xournalState = new();

    public IntPtr Hwnd { get; private set; }
    public Visual RingVisualRoot => RingCanvas;
    public double RingCenterX => _centerX;
    public double RingCenterY => _centerY;
    public event Action<RingAction, string>? ActionSelected;
    public event Action<string>? RingDismissed;

    private sealed class MainBubbleNode
    {
        public required int Index;
        public required RingMainItem Item;
        public required Border Visual;
        public required ScaleTransform ScaleTf;
        public required TranslateTransform PullTf;
        public required double AnchorX;
        public required double AnchorY;
        public required Color AccentColor;
        public required bool IsActiveVisual;
        public Spring1D ScaleSpring = new(1.0);
        public Spring1D PullXSpring = new(0.0);
        public Spring1D PullYSpring = new(0.0);
    }

    private sealed class SubBubbleNode
    {
        public required int Index;
        public required RingSubItem Item;
        public required Border Visual;
        public required ScaleTransform ScaleTf;
        public required TranslateTransform OffsetTf;
        public required double ParentAnchorX;
        public required double ParentAnchorY;
        public required double AnchorX;
        public required double AnchorY;
        public required Color AccentColor;
        public required bool IsActiveVisual;
        public required double DelaySeconds;
        public double AgeSeconds;
        public Spring1D FanSpring = new(0.0);
        public Spring1D ScaleSpring = new(0.50);
        public Spring1D PullXSpring = new(0.0);
        public Spring1D PullYSpring = new(0.0);
    }

    public ActionRingWindow(AppSettings settings, List<RingMainItem> initialItems)
    {
        InitializeComponent();
        _settings = settings;
        _items = initialItems;

        _subRingHoverTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher);
        _subRingHoverTimer.Tick += (_, _) =>
        {
            _subRingHoverTimer.Stop();
            if (_isOpen && !_isClosingAnimation && _pendingSubParentIndex >= 0 && _pendingSubParentIndex < _mainNodes.Count)
            {
                OpenSubRing(_pendingSubParentIndex);
            }
        };

        SourceInitialized += OnSourceInitialized;
    }

    public void UpdateItems(List<RingMainItem> items) => _items = items;

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        Hwnd = new WindowInteropHelper(this).Handle;
        int exStyle = Win32.GetWindowLong(Hwnd, Win32.GWL_EXSTYLE);
        exStyle |= Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_TOPMOST;
        Win32.SetWindowLong(Hwnd, Win32.GWL_EXSTYLE, exStyle);

        var source = HwndSource.FromHwnd(Hwnd);
        source?.AddHook(WndProc);
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32.WM_MOUSEACTIVATE)
        {
            handled = true;
            return new IntPtr(Win32.MA_NOACTIVATE);
        }
        return IntPtr.Zero;
    }

    public void ShowAtScreenPoint(int screenX, int screenY, XournalState state, bool scrollZoomLocked)
    {
        _xournalState = state;
        _scrollZoomLocked = scrollZoomLocked;
        _isOpen = true;
        _isClosingAnimation = false;
        _openedAtMs = Environment.TickCount64;
        _openSubParentIndex = -1;
        _pendingSubParentIndex = -1;
        _currentHit = new(RingHitTester.HitKind.None, -1);
        _pointerDownOnOverlay = false;
        _subRingHoverTimer.Stop();
        _subRingHoverTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(_settings.SubRingHoverDelayMs, 40, 260));

        RootBackdrop.IsHitTestVisible = true;

        var (workArea, scaleX, scaleY) = Win32.GetMonitorMetricsAt(screenX, screenY);

        double workLeftDip = workArea.Left / scaleX;
        double workTopDip = workArea.Top / scaleY;
        _workWidth = workArea.Width / scaleX;
        _workHeight = workArea.Height / scaleY;

        Left = workLeftDip;
        Top = workTopDip;
        Width = _workWidth;
        Height = _workHeight;

        double localX = (screenX - workArea.Left) / scaleX;
        double localY = (screenY - workArea.Top) / scaleY;
        _lastPointer = new Point(localX, localY);
        _hasPointer = true;

        _activeScale = Math.Clamp(_settings.RingScale, 0.80, 1.35);
        double clampedExtent = RingGeometry.OuterRingExtent * _activeScale;
        var clamped = RingGeometry.ClampRingCenter(localX, localY, 0, 0, _workWidth, _workHeight, clampedExtent);
        _centerX = clamped.X;
        _centerY = clamped.Y;

        BuildMainRing(_activeScale);

        if (_settings.ReducedMotion)
        {
            _ringOpenSpring.Snap(1.0);
            _ringOpacitySpring.Snap(_settings.RingOpacity);
            ApplyRingRootTransform();
        }
        else
        {
            _ringOpenSpring = new Spring1D(0.64) { Velocity = 3.4 };
            _ringOpacitySpring = new Spring1D(0.0);
            ApplyRingRootTransform();
        }

        if (!IsVisible) Show();
        Topmost = true;
        StartRenderLoop();
    }

    public void HideRing(string reason, bool immediate = false)
    {
        if (!_isOpen && !_isClosingAnimation) return;

        _subRingHoverTimer.Stop();
        _pendingSubParentIndex = -1;
        TooltipPill.Visibility = Visibility.Collapsed;
        if (RootBackdrop.IsMouseCaptured) RootBackdrop.ReleaseMouseCapture();
        RootBackdrop.IsHitTestVisible = false;

        if (immediate || _settings.ReducedMotion)
        {
            FinishHide(reason);
            return;
        }

        _isClosingAnimation = true;
        _pendingCloseReason = reason;
        StartRenderLoop();
    }

    private void FinishHide(string reason)
    {
        _isOpen = false;
        _isClosingAnimation = false;
        _openSubParentIndex = -1;
        _pendingSubParentIndex = -1;
        _currentHit = new(RingHitTester.HitKind.None, -1);
        _pointerDownOnOverlay = false;
        StopRenderLoop();
        SubRingLayer.Children.Clear();
        ExitingSubRingLayer.Children.Clear();
        _subNodes.Clear();
        _exitingSubNodes.Clear();
        Hide();
        RingDismissed?.Invoke(reason);
    }

    public void ForceOpenSubRingForPreview(int parentIndex)
    {
        if (parentIndex >= 0 && parentIndex < _mainNodes.Count)
        {
            OpenSubRing(parentIndex);
            foreach (var sn in _subNodes)
            {
                sn.AgeSeconds = 1.0;
                sn.FanSpring.Snap(1.0);
                sn.ScaleSpring.Snap(1.0);
                ApplySubNodeTransform(sn);
                sn.Visual.Opacity = 1.0;
            }
            _ringOpenSpring.Snap(1.0);
            _ringOpacitySpring.Snap(1.0);
            ApplyRingRootTransform();
        }
    }

    private void BuildMainRing(double scale)
    {
        MainRingLayer.Children.Clear();
        SubRingLayer.Children.Clear();
        ExitingSubRingLayer.Children.Clear();
        _mainNodes.Clear();
        _subNodes.Clear();
        _exitingSubNodes.Clear();
        TooltipPill.Visibility = Visibility.Collapsed;

        _ringRootScale = new ScaleTransform(1, 1, _centerX, _centerY);
        MainRingLayer.RenderTransform = _ringRootScale;
        SubRingLayer.RenderTransform = _ringRootScale;
        ExitingSubRingLayer.RenderTransform = _ringRootScale;

        double ringRadius = RingGeometry.MainRingRadius * scale;
        double bubbleSize = RingGeometry.MainBubbleSize * scale;
        double hubSize = RingGeometry.CenterHubSize * scale;

        // Refined Logitech Actions Ring frosted dark-glass donut track (crystal-clear center, zero fog/glow)
        double outerR = ringRadius + bubbleSize * 0.67;
        double innerR = ringRadius - bubbleSize * 0.60;
        var donutGeometry = new CombinedGeometry(
            GeometryCombineMode.Exclude,
            new EllipseGeometry(new Point(_centerX, _centerY), outerR, outerR),
            new EllipseGeometry(new Point(_centerX, _centerY), innerR, innerR));

        var donutFill = new LinearGradientBrush(
            Color.FromArgb(234, 26, 32, 45),
            Color.FromArgb(230, 15, 19, 28),
            new Point(0, 0), new Point(0, 1));

        var halo = new Path
        {
            Data = donutGeometry,
            Fill = donutFill,
            Stroke = new SolidColorBrush(Color.FromArgb(62, 255, 255, 255)),
            StrokeThickness = 1.0,
            Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Opacity = 0.30, Color = Colors.Black }
        };
        MainRingLayer.Children.Add(halo);

        // Crisp subtle inner hairline glass rim
        var innerRim = new Ellipse
        {
            Width = innerR * 2.0,
            Height = innerR * 2.0,
            Stroke = new SolidColorBrush(Color.FromArgb(34, 255, 255, 255)),
            StrokeThickness = 1.0
        };
        Canvas.SetLeft(innerRim, _centerX - innerR);
        Canvas.SetTop(innerRim, _centerY - innerR);
        MainRingLayer.Children.Add(innerRim);

        // Central Close '×' hub
        _centerHubScale = new ScaleTransform(1, 1);
        _centerHubPull = new TranslateTransform(0, 0);
        _centerScaleSpring = new Spring1D(1.0);
        _centerPullXSpring = new Spring1D(0.0);
        _centerPullYSpring = new Spring1D(0.0);

        var hubTfGroup = new TransformGroup();
        hubTfGroup.Children.Add(_centerHubScale);
        hubTfGroup.Children.Add(_centerHubPull);

        _centerHub = new Border
        {
            Width = hubSize,
            Height = hubSize,
            CornerRadius = new CornerRadius(hubSize / 2.0),
            Background = new LinearGradientBrush(
                Color.FromArgb(248, 34, 40, 54),
                Color.FromArgb(248, 22, 26, 36),
                new Point(0, 0), new Point(0, 1)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(82, 255, 255, 255)),
            BorderThickness = new Thickness(1.2),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = hubTfGroup,
            Effect = CreateNeutralShadow(),
            Child = new Path
            {
                Data = Geometry.Parse("M6 6 L18 18 M18 6 L6 18"),
                Stroke = new SolidColorBrush(Color.FromRgb(230, 236, 245)),
                StrokeThickness = 2.0,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Width = 16 * scale,
                Height = 16 * scale,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        Canvas.SetLeft(_centerHub, _centerX - hubSize / 2.0);
        Canvas.SetTop(_centerHub, _centerY - hubSize / 2.0);
        MainRingLayer.Children.Add(_centerHub);

        // Main circular floating bubbles
        for (int i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            var pos = RingGeometry.GetMainSlotCenter(_centerX, _centerY, i, _items.Count, ringRadius);
            var node = CreateMainNode(i, item, pos.X, pos.Y, bubbleSize, scale);
            _mainNodes.Add(node);
            MainRingLayer.Children.Add(node.Visual);
        }
    }

    private MainBubbleNode CreateMainNode(int index, RingMainItem item, double anchorX, double anchorY, double size, double scale)
    {
        var accent = ParseHex(item.AccentHex, ParseHex(_settings.ThemeAccentHex, Color.FromRgb(0, 200, 168)));
        bool isScrollLocked = item.IsScrollLockSlot && _scrollZoomLocked;
        bool isActiveTool = !string.IsNullOrEmpty(item.ActiveMatchTool) &&
                            string.Equals(_xournalState.Tool, item.ActiveMatchTool, StringComparison.OrdinalIgnoreCase);

        if (isScrollLocked) accent = Color.FromRgb(245, 158, 11);

        string iconPath = item.IsScrollLockSlot
            ? IconLibrary.GetPath(_scrollZoomLocked ? "lock_closed" : "lock_open")
            : item.ResolveIconPath();

        bool isGeminiIcon = string.Equals(item.IconKey, "gemini", StringComparison.OrdinalIgnoreCase);

        var iconStroke = isScrollLocked
            ? Color.FromRgb(254, 240, 138)
            : (isGeminiIcon ? Color.FromRgb(147, 197, 253) : Color.FromRgb(238, 242, 248));

        var iconVisual = new Path
        {
            Data = Geometry.Parse(iconPath),
            Stroke = new SolidColorBrush(iconStroke),
            Fill = isGeminiIcon ? new SolidColorBrush(Color.FromArgb(215, 110, 156, 255)) : Brushes.Transparent,
            StrokeThickness = isGeminiIcon ? 1.4 : 1.85,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Width = 21 * scale,
            Height = 21 * scale,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        var grid = new Grid();
        grid.Children.Add(iconVisual);

        if (item.Id == "pen" && _xournalState.PenColor >= 0)
        {
            grid.Children.Add(new Ellipse
            {
                Width = 9 * scale,
                Height = 9 * scale,
                Fill = new SolidColorBrush(IntToColor(_xournalState.PenColor)),
                Stroke = Brushes.White,
                StrokeThickness = 1.25,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 5.5 * scale, 5.5 * scale)
            });
        }
        else if (item.SubItems.Count > 0)
        {
            grid.Children.Add(new Ellipse
            {
                Width = 4.5 * scale,
                Height = 4.5 * scale,
                Fill = new SolidColorBrush(Color.FromArgb(180, accent.R, accent.G, accent.B)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 4.5 * scale)
            });
        }

        var scaleTf = new ScaleTransform(1.0, 1.0);
        var pullTf = new TranslateTransform(0.0, 0.0);
        var tfGroup = new TransformGroup();
        tfGroup.Children.Add(scaleTf);
        tfGroup.Children.Add(pullTf);

        bool activeVis = isActiveTool || isScrollLocked;
        var border = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2.0),
            Background = new SolidColorBrush(isScrollLocked
                ? Color.FromArgb(245, 70, 45, 14)
                : (isActiveTool ? Color.FromArgb(246, 35, 48, 66) : Color.FromArgb(245, 31, 36, 48))),
            BorderBrush = new SolidColorBrush(activeVis
                ? Color.FromArgb(235, accent.R, accent.G, accent.B)
                : Color.FromArgb(56, 255, 255, 255)),
            BorderThickness = new Thickness(activeVis ? 2.0 : 1.15),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = tfGroup,
            Effect = CreateNeutralShadow(),
            Child = grid
        };

        Canvas.SetLeft(border, anchorX - size / 2.0);
        Canvas.SetTop(border, anchorY - size / 2.0);

        return new MainBubbleNode
        {
            Index = index,
            Item = item,
            Visual = border,
            ScaleTf = scaleTf,
            PullTf = pullTf,
            AnchorX = anchorX,
            AnchorY = anchorY,
            AccentColor = accent,
            IsActiveVisual = activeVis
        };
    }

    private void OpenSubRing(int parentIndex)
    {
        if (_openSubParentIndex == parentIndex) return;
        CloseSubRingAnimated();

        if (parentIndex < 0 || parentIndex >= _mainNodes.Count) return;
        var parent = _mainNodes[parentIndex];
        if (parent.Item.SubItems.Count == 0) return;

        _openSubParentIndex = parentIndex;
        double subSize = RingGeometry.SubBubbleSize * _activeScale;

        var mainCenters = _mainNodes.Select(n => new RingGeometry.Point2D(n.AnchorX, n.AnchorY)).ToList();
        var positions = RingGeometry.GetSubRingCenters(
            _centerX, _centerY,
            parent.AnchorX, parent.AnchorY,
            parent.Item.SubItems.Count,
            0, 0, _workWidth, _workHeight,
            _activeScale,
            mainCenters);

        for (int i = 0; i < parent.Item.SubItems.Count; i++)
        {
            var sub = parent.Item.SubItems[i];
            var pt = positions[i];
            var node = CreateSubNode(i, sub, parent, pt.X, pt.Y, subSize);
            _subNodes.Add(node);
            SubRingLayer.Children.Add(node.Visual);
        }
    }

    private void CloseSubRingAnimated()
    {
        if (_subNodes.Count > 0)
        {
            if (_settings.ReducedMotion)
            {
                SubRingLayer.Children.Clear();
                _subNodes.Clear();
            }
            else
            {
                // Move current sub-bubbles cleanly to ExitingSubRingLayer for fluid spring collapse!
                foreach (var sn in _subNodes)
                {
                    SubRingLayer.Children.Remove(sn.Visual);
                    ExitingSubRingLayer.Children.Add(sn.Visual);
                    _exitingSubNodes.Add(sn);
                }
                _subNodes.Clear();
            }
        }
        _openSubParentIndex = -1;
    }

    private SubBubbleNode CreateSubNode(int index, RingSubItem sub, MainBubbleNode parent, double anchorX, double anchorY, double size)
    {
        var accent = ParseHex(sub.AccentHex ?? parent.Item.AccentHex, parent.AccentColor);
        bool isActive = IsSubItemActive(sub);

        UIElement child;
        if (!string.IsNullOrEmpty(sub.SwatchHex))
        {
            var swatch = ParseHex(sub.SwatchHex, Colors.White);
            child = new Ellipse
            {
                Width = 22 * _activeScale,
                Height = 22 * _activeScale,
                Fill = new SolidColorBrush(swatch),
                Stroke = new SolidColorBrush(Color.FromArgb(232, 255, 255, 255)),
                StrokeThickness = isActive ? 2.4 : 1.4,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }
        else if (sub.SizeDotDiameter > 0)
        {
            double d = sub.SizeDotDiameter * _activeScale;
            child = new Ellipse
            {
                Width = d,
                Height = d,
                Fill = new SolidColorBrush(Color.FromRgb(238, 242, 248)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }
        else if (!string.IsNullOrEmpty(sub.ResolveIconPath()))
        {
            child = new Path
            {
                Data = Geometry.Parse(sub.ResolveIconPath()!),
                Stroke = new SolidColorBrush(Color.FromRgb(238, 242, 248)),
                StrokeThickness = 1.85,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Width = 18 * _activeScale,
                Height = 18 * _activeScale,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }
        else
        {
            child = new TextBlock
            {
                Text = sub.BadgeText ?? "•",
                Foreground = new SolidColorBrush(Color.FromRgb(241, 245, 249)),
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                FontSize = 10.5 * _activeScale,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        var scaleTf = new ScaleTransform(_settings.ReducedMotion ? 1.0 : 0.50, _settings.ReducedMotion ? 1.0 : 0.50);
        var offsetTf = new TranslateTransform(
            _settings.ReducedMotion ? 0 : (parent.AnchorX - anchorX),
            _settings.ReducedMotion ? 0 : (parent.AnchorY - anchorY));
        var tfGroup = new TransformGroup();
        tfGroup.Children.Add(scaleTf);
        tfGroup.Children.Add(offsetTf);

        var border = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2.0),
            Background = new SolidColorBrush(isActive ? Color.FromArgb(250, 42, 55, 75) : Color.FromArgb(245, 26, 30, 40)),
            BorderBrush = new SolidColorBrush(isActive ? accent : Color.FromArgb(72, 255, 255, 255)),
            BorderThickness = new Thickness(isActive ? 2.0 : 1.15),
            Opacity = _settings.ReducedMotion ? 1.0 : 0.0,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = tfGroup,
            Effect = CreateNeutralShadow(),
            Child = child
        };

        Canvas.SetLeft(border, anchorX - size / 2.0);
        Canvas.SetTop(border, anchorY - size / 2.0);

        var node = new SubBubbleNode
        {
            Index = index,
            Item = sub,
            Visual = border,
            ScaleTf = scaleTf,
            OffsetTf = offsetTf,
            ParentAnchorX = parent.AnchorX,
            ParentAnchorY = parent.AnchorY,
            AnchorX = anchorX,
            AnchorY = anchorY,
            AccentColor = accent,
            IsActiveVisual = isActive,
            DelaySeconds = _settings.ReducedMotion ? 0 : Math.Min(index * 0.012, 0.085)
        };
        if (_settings.ReducedMotion)
        {
            node.FanSpring.Snap(1.0);
            node.ScaleSpring.Snap(1.0);
        }
        return node;
    }

    // =========================================================================
    // 60fps+ Display-Synchronized Physics Loop (Zero idle CPU when hidden!)
    // =========================================================================
    private void StartRenderLoop()
    {
        if (_isRenderingHooked) return;
        _isRenderingHooked = true;
        _frameClock.Restart();
        _lastFrameTicks = 0;
        CompositionTarget.Rendering += OnCompositionRendering;
    }

    private void StopRenderLoop()
    {
        if (!_isRenderingHooked) return;
        _isRenderingHooked = false;
        CompositionTarget.Rendering -= OnCompositionRendering;
        _frameClock.Stop();
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        long nowTicks = _frameClock.ElapsedTicks;
        double rawDt = _lastFrameTicks == 0
            ? (1.0 / 60.0)
            : (double)(nowTicks - _lastFrameTicks) / Stopwatch.Frequency;
        _lastFrameTicks = nowTicks;

        double speed = Math.Clamp(_settings.AnimationSpeed, 0.55, 1.80);
        double dt = Math.Clamp(rawDt, 0.001, 0.033) * speed;

        // 1. Snappy elastic open / close spring
        if (_isClosingAnimation)
        {
            _ringOpenSpring.Step(0.74, stiffness: 640, damping: 36, dt);
            _ringOpacitySpring.Step(0.0, stiffness: 520, damping: 36, dt);
            ApplyRingRootTransform();

            if (_ringOpacitySpring.Value <= 0.03)
            {
                FinishHide(_pendingCloseReason);
            }
            return;
        }

        if (!_settings.ReducedMotion)
        {
            _ringOpenSpring.Step(1.0, stiffness: 540, damping: 26, dt);
            _ringOpacitySpring.Step(_settings.RingOpacity, stiffness: 420, damping: 30, dt);
            ApplyRingRootTransform();
        }

        bool pullEnabled = _settings.MagneticPullEnabled && !_settings.ReducedMotion;
        double pullStrength = Math.Clamp(_settings.MagneticPullStrength, 0.0, 1.0);

        // 2. Center close hub spring
        bool centerHovered = _currentHit.Kind == RingHitTester.HitKind.CenterClose;
        bool centerPressed = _pointerDownOnOverlay && centerHovered;
        double targetCenterScale = centerPressed ? 0.94 : (centerHovered ? 1.15 : 1.0);
        var (cPullX, cPullY) = (centerHovered && pullEnabled && _hasPointer)
            ? RingHitTester.ComputeMagneticPull(_lastPointer.X, _lastPointer.Y, _centerX, _centerY, pullStrength, 4.2 * _activeScale)
            : (0.0, 0.0);

        if (_settings.ReducedMotion)
        {
            _centerScaleSpring.Snap(targetCenterScale);
            _centerPullXSpring.Snap(0);
            _centerPullYSpring.Snap(0);
        }
        else
        {
            _centerScaleSpring.Step(targetCenterScale, stiffness: 540, damping: 27, dt);
            _centerPullXSpring.Step(cPullX, stiffness: 460, damping: 28, dt);
            _centerPullYSpring.Step(cPullY, stiffness: 460, damping: 28, dt);
        }
        _centerHubScale.ScaleX = _centerScaleSpring.Value;
        _centerHubScale.ScaleY = _centerScaleSpring.Value;
        _centerHubPull.X = _centerPullXSpring.Value;
        _centerHubPull.Y = _centerPullYSpring.Value;

        // 3. Main bubbles: smooth hover scale + subtle stylus magnetic pull + tactile press dip
        double maxMainPull = 5.8 * _activeScale;
        for (int i = 0; i < _mainNodes.Count; i++)
        {
            var n = _mainNodes[i];
            bool hovered = _currentHit.Kind == RingHitTester.HitKind.MainBubble && _currentHit.Index == i;
            bool pressed = _pointerDownOnOverlay && hovered;
            bool subOpenForMe = _openSubParentIndex == i;

            double targetScale = pressed ? 1.06 : (hovered ? 1.19 : (subOpenForMe ? 1.08 : 1.0));
            var (tx, ty) = (hovered && pullEnabled && _hasPointer)
                ? RingHitTester.ComputeMagneticPull(_lastPointer.X, _lastPointer.Y, n.AnchorX, n.AnchorY, pullStrength, maxMainPull)
                : (0.0, 0.0);

            if (_settings.ReducedMotion)
            {
                n.ScaleSpring.Snap(targetScale);
                n.PullXSpring.Snap(0);
                n.PullYSpring.Snap(0);
            }
            else
            {
                n.ScaleSpring.Step(targetScale, stiffness: 560, damping: 26, dt);
                n.PullXSpring.Step(tx, stiffness: 470, damping: 28, dt);
                n.PullYSpring.Step(ty, stiffness: 470, damping: 28, dt);
            }

            n.ScaleTf.ScaleX = n.ScaleSpring.Value;
            n.ScaleTf.ScaleY = n.ScaleSpring.Value;
            n.PullTf.X = n.PullXSpring.Value;
            n.PullTf.Y = n.PullYSpring.Value;
        }

        // 4. Active sub-menu fluid fan-out + hover scale & magnetic pull
        double maxSubPull = 4.4 * _activeScale;
        for (int i = 0; i < _subNodes.Count; i++)
        {
            var sn = _subNodes[i];
            bool hovered = _currentHit.Kind == RingHitTester.HitKind.SubBubble && _currentHit.Index == i;
            bool pressed = _pointerDownOnOverlay && hovered;

            if (!_settings.ReducedMotion)
            {
                sn.AgeSeconds += dt;
                if (sn.AgeSeconds >= sn.DelaySeconds)
                {
                    sn.FanSpring.Step(1.0, stiffness: 530, damping: 26, dt);
                    double targetScale = pressed ? 1.05 : (hovered ? 1.19 : 1.0);
                    sn.ScaleSpring.Step(targetScale, stiffness: 560, damping: 27, dt);
                    sn.Visual.Opacity = Math.Clamp(sn.FanSpring.Value * 1.18, 0.0, 1.0);
                }

                var (stx, sty) = (hovered && pullEnabled && _hasPointer)
                    ? RingHitTester.ComputeMagneticPull(_lastPointer.X, _lastPointer.Y, sn.AnchorX, sn.AnchorY, pullStrength, maxSubPull)
                    : (0.0, 0.0);

                sn.PullXSpring.Step(stx, stiffness: 460, damping: 28, dt);
                sn.PullYSpring.Step(sty, stiffness: 460, damping: 28, dt);
            }
            else
            {
                sn.FanSpring.Snap(1.0);
                sn.ScaleSpring.Snap(hovered ? 1.14 : 1.0);
                sn.PullXSpring.Snap(0);
                sn.PullYSpring.Snap(0);
                sn.Visual.Opacity = 1.0;
            }

            ApplySubNodeTransform(sn);
        }

        // 5. Exiting sub-menu fluid collapse back into parent bubble
        for (int i = _exitingSubNodes.Count - 1; i >= 0; i--)
        {
            var ex = _exitingSubNodes[i];
            ex.FanSpring.Step(0.0, stiffness: 560, damping: 34, dt);
            ex.ScaleSpring.Step(0.45, stiffness: 560, damping: 34, dt);
            ex.PullXSpring.Step(0.0, stiffness: 560, damping: 34, dt);
            ex.PullYSpring.Step(0.0, stiffness: 560, damping: 34, dt);
            ex.Visual.Opacity = Math.Clamp(ex.FanSpring.Value, 0.0, 1.0);
            ApplySubNodeTransform(ex);

            if (ex.FanSpring.Value <= 0.04)
            {
                ExitingSubRingLayer.Children.Remove(ex.Visual);
                _exitingSubNodes.RemoveAt(i);
            }
        }
    }

    private void ApplyRingRootTransform()
    {
        double s = Math.Clamp(_ringOpenSpring.Value, 0.4, 1.25);
        _ringRootScale.ScaleX = s;
        _ringRootScale.ScaleY = s;
        double op = Math.Clamp(_ringOpacitySpring.Value, 0.0, 1.0);
        MainRingLayer.Opacity = op;
        SubRingLayer.Opacity = op;
        ExitingSubRingLayer.Opacity = op;
    }

    private static void ApplySubNodeTransform(SubBubbleNode sn)
    {
        double t = sn.FanSpring.Value;
        double baseOffsetX = (1.0 - t) * (sn.ParentAnchorX - sn.AnchorX);
        double baseOffsetY = (1.0 - t) * (sn.ParentAnchorY - sn.AnchorY);
        sn.OffsetTf.X = baseOffsetX + sn.PullXSpring.Value;
        sn.OffsetTf.Y = baseOffsetY + sn.PullYSpring.Value;
        sn.ScaleTf.ScaleX = Math.Clamp(sn.ScaleSpring.Value, 0.2, 1.4);
        sn.ScaleTf.ScaleY = Math.Clamp(sn.ScaleSpring.Value, 0.2, 1.4);
    }

    // =========================================================================
    // Pure Immutable Anchor-Based Pointer Handling
    // =========================================================================
    private void RootBackdrop_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isOpen || _isClosingAnimation) return;

        var pt = e.GetPosition(RingCanvas);
        _lastPointer = pt;
        _hasPointer = true;

        var hit = PerformAnchorHitTest(pt);
        if (hit != _currentHit)
        {
            var prev = _currentHit;
            _currentHit = hit;
            OnHitChanged(prev, hit);
        }

        if (_openSubParentIndex >= 0 && hit.Kind != RingHitTester.HitKind.SubBubble)
        {
            bool hoveringOpenParent = hit.Kind == RingHitTester.HitKind.MainBubble && hit.Index == _openSubParentIndex;
            if (!hoveringOpenParent && !IsInsideSubCorridor(pt))
            {
                CloseSubRingAnimated();
                RefreshMainVisualStates();
            }
        }
    }

    private void RootBackdrop_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (!_isOpen || _isClosingAnimation) return;

        var pt = e.GetPosition(RingCanvas);
        _lastPointer = pt;
        _hasPointer = true;
        var hit = PerformAnchorHitTest(pt);
        if (hit != _currentHit)
        {
            var prev = _currentHit;
            _currentHit = hit;
            OnHitChanged(prev, hit);
        }

        // Capture pointer cleanly until MouseLeftButtonUp so:
        //  1) Zero pointer-up or stray strokes ever pass through to Xournal++ underneath
        //  2) Stylus tip is 100% lifted before dispatching Xournal++ shortcuts, Win+V Clipboard, or Compact Keyboard
        //  3) Both quick 1-tap AND press-drag-release onto sub-menu items work seamlessly!
        _pointerDownOnOverlay = true;
        _pointerDownHit = hit;
        RootBackdrop.CaptureMouse();
    }

    private void RootBackdrop_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (RootBackdrop.IsMouseCaptured)
            RootBackdrop.ReleaseMouseCapture();

        if (!_isOpen || _isClosingAnimation)
        {
            _pointerDownOnOverlay = false;
            return;
        }

        _pointerDownOnOverlay = false;
        var pt = e.GetPosition(RingCanvas);
        _lastPointer = pt;
        var upHit = PerformAnchorHitTest(pt);
        long elapsed = Environment.TickCount64 - _openedAtMs;

        // If user dragged onto a sub-menu bubble, select it; otherwise fall back cleanly to tapped bubble
        var finalHit = upHit.Kind != RingHitTester.HitKind.None ? upHit : _pointerDownHit;

        if (finalHit.Kind == RingHitTester.HitKind.SubBubble && finalHit.Index >= 0 && finalHit.Index < _subNodes.Count)
        {
            var sub = _subNodes[finalHit.Index].Item;
            TriggerAction(sub.Action, sub.Label);
        }
        else if (finalHit.Kind == RingHitTester.HitKind.MainBubble && finalHit.Index >= 0 && finalHit.Index < _mainNodes.Count)
        {
            if (elapsed < 60) return;
            var main = _mainNodes[finalHit.Index].Item;
            TriggerAction(main.DirectAction, main.Label);
        }
        else if (finalHit.Kind == RingHitTester.HitKind.CenterClose)
        {
            if (elapsed >= 110) HideRing("center_close");
        }
        else
        {
            if (elapsed >= 110) HideRing("outside_tap");
        }
    }

    private void RootBackdrop_LostMouseCapture(object sender, MouseEventArgs e)
    {
        _pointerDownOnOverlay = false;
    }

    private void RootBackdrop_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if ((Environment.TickCount64 - _openedAtMs) >= 130)
            HideRing("outside_right_tap");
    }

    private RingHitTester.HitResult PerformAnchorHitTest(Point pt)
    {
        var mainAnchors = new (double X, double Y)[_mainNodes.Count];
        for (int i = 0; i < _mainNodes.Count; i++)
            mainAnchors[i] = (_mainNodes[i].AnchorX, _mainNodes[i].AnchorY);

        var subAnchors = new (double X, double Y)[_subNodes.Count];
        for (int i = 0; i < _subNodes.Count; i++)
            subAnchors[i] = (_subNodes[i].AnchorX, _subNodes[i].AnchorY);

        return RingHitTester.HitTest(
            pt.X, pt.Y,
            _centerX, _centerY,
            centerHitRadius: (RingGeometry.CenterHubSize * _activeScale) * 0.56,
            mainAnchors,
            mainHitRadius: (RingGeometry.MainBubbleSize * _activeScale) * 0.60,
            subAnchors,
            subHitRadius: (RingGeometry.SubBubbleSize * _activeScale) * 0.58);
    }

    private bool IsInsideSubCorridor(Point pt)
    {
        if (_openSubParentIndex < 0 || _openSubParentIndex >= _mainNodes.Count) return false;
        var parent = _mainNodes[_openSubParentIndex];
        if (double.Hypot(pt.X - parent.AnchorX, pt.Y - parent.AnchorY) <= 78 * _activeScale)
            return true;

        foreach (var sn in _subNodes)
        {
            if (double.Hypot(pt.X - sn.AnchorX, pt.Y - sn.AnchorY) <= 64 * _activeScale)
                return true;
        }
        return false;
    }

    private void OnHitChanged(RingHitTester.HitResult prev, RingHitTester.HitResult curr)
    {
        RefreshMainVisualStates();
        RefreshSubVisualStates();

        if (_centerHub is not null)
        {
            _centerHub.BorderBrush = curr.Kind == RingHitTester.HitKind.CenterClose
                ? new SolidColorBrush(Color.FromArgb(200, 248, 113, 113))
                : new SolidColorBrush(Color.FromArgb(72, 255, 255, 255));
        }

        if (curr.Kind == RingHitTester.HitKind.CenterClose)
        {
            ShowTooltip("Close Ring", "Esc / Tap outside", "#F87171");
            _pendingSubParentIndex = -1;
            _subRingHoverTimer.Stop();
        }
        else if (curr.Kind == RingHitTester.HitKind.MainBubble && curr.Index >= 0 && curr.Index < _mainNodes.Count)
        {
            var n = _mainNodes[curr.Index];
            string primary = n.Item.IsScrollLockSlot
                ? (_scrollZoomLocked ? "Unlock Scroll & Zoom" : "Lock Scroll & Zoom")
                : n.Item.Label;
            string secondary = n.Item.SubItems.Count > 0
                ? $"Tap: Instant • Hover: {n.Item.SubLabel}"
                : (n.Item.SubLabel ?? "Tap to run");
            ShowTooltip(primary, secondary, n.Item.AccentHex);

            if (n.Item.SubItems.Count > 0)
            {
                if (_openSubParentIndex != curr.Index)
                {
                    _pendingSubParentIndex = curr.Index;
                    _subRingHoverTimer.Stop();
                    _subRingHoverTimer.Start();
                }
            }
            else
            {
                _pendingSubParentIndex = -1;
                _subRingHoverTimer.Stop();
                CloseSubRingAnimated();
            }
        }
        else if (curr.Kind == RingHitTester.HitKind.SubBubble && curr.Index >= 0 && curr.Index < _subNodes.Count)
        {
            var sn = _subNodes[curr.Index];
            ShowTooltip(sn.Item.Label, sn.IsActiveVisual ? "Active" : "Tap to select", sn.Item.SwatchHex ?? sn.Item.AccentHex ?? "#00C8A8");
        }
        else
        {
            TooltipPill.Visibility = Visibility.Collapsed;
            _pendingSubParentIndex = -1;
            _subRingHoverTimer.Stop();
        }
    }

    private void RefreshMainVisualStates()
    {
        for (int i = 0; i < _mainNodes.Count; i++)
        {
            var n = _mainNodes[i];
            bool hovered = (_currentHit.Kind == RingHitTester.HitKind.MainBubble && _currentHit.Index == i) || _openSubParentIndex == i;
            if (hovered)
            {
                n.Visual.BorderBrush = new SolidColorBrush(n.AccentColor);
                n.Visual.BorderThickness = new Thickness(2.2);
                n.Visual.Background = new SolidColorBrush(Color.FromArgb(252, 44, 52, 68));
            }
            else
            {
                bool isScrollLocked = n.Item.IsScrollLockSlot && _scrollZoomLocked;
                n.Visual.Background = new SolidColorBrush(isScrollLocked
                    ? Color.FromArgb(245, 70, 45, 14)
                    : (n.IsActiveVisual ? Color.FromArgb(246, 35, 48, 66) : Color.FromArgb(245, 31, 36, 48)));
                n.Visual.BorderBrush = new SolidColorBrush(n.IsActiveVisual
                    ? Color.FromArgb(235, n.AccentColor.R, n.AccentColor.G, n.AccentColor.B)
                    : Color.FromArgb(56, 255, 255, 255));
                n.Visual.BorderThickness = new Thickness(n.IsActiveVisual ? 2.0 : 1.15);
            }
        }
    }

    private void RefreshSubVisualStates()
    {
        for (int i = 0; i < _subNodes.Count; i++)
        {
            var sn = _subNodes[i];
            bool hovered = _currentHit.Kind == RingHitTester.HitKind.SubBubble && _currentHit.Index == i;
            if (hovered)
            {
                sn.Visual.BorderBrush = new SolidColorBrush(sn.AccentColor);
                sn.Visual.BorderThickness = new Thickness(2.2);
                sn.Visual.Background = new SolidColorBrush(Color.FromArgb(252, 46, 54, 72));
            }
            else
            {
                sn.Visual.BorderBrush = new SolidColorBrush(sn.IsActiveVisual ? sn.AccentColor : Color.FromArgb(72, 255, 255, 255));
                sn.Visual.BorderThickness = new Thickness(sn.IsActiveVisual ? 2.0 : 1.15);
                sn.Visual.Background = new SolidColorBrush(sn.IsActiveVisual ? Color.FromArgb(250, 42, 55, 75) : Color.FromArgb(245, 26, 30, 40));
            }
        }
    }

    private void TriggerAction(RingAction action, string label)
    {
        HideRing($"selected:{label}");
        ActionSelected?.Invoke(action, label);
    }

    private bool IsSubItemActive(RingSubItem sub)
    {
        if (sub.ActiveMatchColor.HasValue)
        {
            if (string.Equals(sub.ActiveMatchTool, "pen", StringComparison.OrdinalIgnoreCase))
                return _xournalState.PenColor == sub.ActiveMatchColor.Value;
            return _xournalState.Color == sub.ActiveMatchColor.Value;
        }
        if (!string.IsNullOrEmpty(sub.ActiveMatchSize))
            return string.Equals(_xournalState.PenSize, sub.ActiveMatchSize, StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(sub.ActiveMatchEraserType))
            return string.Equals(_xournalState.EraserType, sub.ActiveMatchEraserType, StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(sub.ActiveMatchPageBg))
            return string.Equals(_xournalState.PageBg, sub.ActiveMatchPageBg, StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(sub.ActiveMatchTool))
            return string.Equals(_xournalState.Tool, sub.ActiveMatchTool, StringComparison.OrdinalIgnoreCase);
        return false;
    }

    private void ShowTooltip(string primary, string secondary, string accentHex)
    {
        if (!_settings.ShowTooltips)
        {
            TooltipPill.Visibility = Visibility.Collapsed;
            return;
        }

        TooltipPrimary.Text = primary;
        TooltipSecondary.Text = secondary;
        TooltipSecondary.Visibility = string.IsNullOrWhiteSpace(secondary) ? Visibility.Collapsed : Visibility.Visible;
        TooltipAccentDot.Fill = new SolidColorBrush(ParseHex(accentHex, Color.FromRgb(0, 200, 168)));

        TooltipPill.Visibility = Visibility.Visible;
        TooltipPill.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double w = TooltipPill.DesiredSize.Width;
        double h = TooltipPill.DesiredSize.Height;

        double topOffset = RingGeometry.OuterRingExtent * _activeScale + 12;
        double candidateTopY = _centerY - topOffset - h;
        double candidateBottomY = _centerY + topOffset + 12;

        // Avoid colliding with an open sub-ring at the top of the ring
        bool subNearTop = _subNodes.Any(s => s.AnchorY < _centerY - RingGeometry.MainRingRadius * _activeScale * 0.6);
        double ty = (candidateTopY < 12 || (subNearTop && candidateBottomY + h <= _workHeight - 12))
            ? candidateBottomY
            : candidateTopY;
        ty = Math.Clamp(ty, 10, Math.Max(10, _workHeight - h - 10));

        double tx = Math.Clamp(_centerX - w / 2.0, 12, Math.Max(12, _workWidth - w - 12));
        Canvas.SetLeft(TooltipPill, tx);
        Canvas.SetTop(TooltipPill, ty);
    }

    private static DropShadowEffect CreateNeutralShadow() => new()
    {
        BlurRadius = 10,
        ShadowDepth = 2,
        Opacity = 0.28,
        Color = Colors.Black
    };

    private static Color ParseHex(string hex, Color fallback)
    {
        try { return (Color)ColorConverter.ConvertFromString(hex); }
        catch { return fallback; }
    }

    private static Color IntToColor(int rgb)
        => Color.FromRgb((byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));
}
