using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using TatchiPenRingu.Core;
using TatchiPenRingu.Native;

namespace TatchiPenRingu.UI;

public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ToolStripMenuItem _scrollLockItem;
    private readonly ToolStripMenuItem _pauseItem;
    private Icon? _currentIcon;
    private bool _disposed;

    public event Action? OpenSettingsRequested;
    public event Action? OpenTesterRequested;
    public event Action? OpenEditorRequested;
    public event Action? TestRingRequested;
    public event Action? ToggleScrollLockRequested;
    public event Action? OpenKeyboardRequested;
    public event Action? ToggleTriggersRequested;
    public event Action? CheckUpdatesRequested;
    public event Action? ExitRequested;

    public TrayIconService()
    {
        _currentIcon = CreateRingIcon(scrollLocked: false, paused: false);

        var menu = new ContextMenuStrip();
        menu.Items.Add("Open TatchiPen Ringu Settings", null, (_, _) => OpenSettingsRequested?.Invoke());
        menu.Items.Add("Stylus Button Tester & Trigger...", null, (_, _) => OpenTesterRequested?.Invoke());
        menu.Items.Add("Edit Ring & Sub-Menus...", null, (_, _) => OpenEditorRequested?.Invoke());
        menu.Items.Add("Show Action Ring Now (Ctrl+Alt+Space)", null, (_, _) => TestRingRequested?.Invoke());
        menu.Items.Add(new ToolStripSeparator());

        _scrollLockItem = new ToolStripMenuItem("Scroll & Zoom Lock: OFF", null, (_, _) => ToggleScrollLockRequested?.Invoke());
        menu.Items.Add(_scrollLockItem);
        menu.Items.Add("Open Compact Touch Keyboard", null, (_, _) => OpenKeyboardRequested?.Invoke());

        menu.Items.Add(new ToolStripSeparator());
        _pauseItem = new ToolStripMenuItem("Triggers Active (Click to Pause)", null, (_, _) => ToggleTriggersRequested?.Invoke());
        menu.Items.Add(_pauseItem);
        menu.Items.Add("Check for Updates...", null, (_, _) => CheckUpdatesRequested?.Invoke());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit TatchiPen Ringu", null, (_, _) => ExitRequested?.Invoke());

        _notifyIcon = new NotifyIcon
        {
            Icon = _currentIcon,
            Text = $"{AppPaths.AppDisplayName} v{AppPaths.CurrentVersion}",
            Visible = true,
            ContextMenuStrip = menu
        };

        _notifyIcon.DoubleClick += (_, _) => OpenSettingsRequested?.Invoke();
    }

    public void UpdateState(bool scrollLocked, bool triggersEnabled)
    {
        if (_disposed) return;

        _scrollLockItem.Text = scrollLocked ? "Scroll & Zoom Lock: ON (Click to Unlock)" : "Scroll & Zoom Lock: OFF";
        _pauseItem.Text = triggersEnabled ? "Triggers Active (Click to Pause)" : "Triggers PAUSED (Click to Resume)";

        var oldIcon = _currentIcon;
        _currentIcon = CreateRingIcon(scrollLocked, paused: !triggersEnabled);
        _notifyIcon.Icon = _currentIcon;
        oldIcon?.Dispose();

        string suffix = scrollLocked ? " [Scroll Locked]" : (!triggersEnabled ? " [Paused]" : "");
        string text = $"{AppPaths.AppDisplayName} v{AppPaths.CurrentVersion}{suffix}";
        _notifyIcon.Text = text.Length <= 63 ? text : text[..63];
    }

    public void ShowBalloon(string title, string message, ToolTipIcon icon = ToolTipIcon.Info)
    {
        if (_disposed) return;
        try { _notifyIcon.ShowBalloonTip(3000, title, message, icon); } catch { }
    }

    public static Icon CreateRingIcon(bool scrollLocked, bool paused)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using var bgBrush = new SolidBrush(Color.FromArgb(245, 22, 26, 35));
            g.FillEllipse(bgBrush, 1, 1, 30, 30);

            Color accent = paused
                ? Color.FromArgb(255, 148, 163, 184)
                : (scrollLocked ? Color.FromArgb(255, 245, 158, 11) : Color.FromArgb(255, 0, 200, 168));

            using var ringPen = new Pen(accent, 2.8f);
            g.DrawEllipse(ringPen, 4, 4, 24, 24);

            using var dotBrush = new SolidBrush(Color.White);
            g.FillEllipse(dotBrush, 14, 2, 4, 4);
            g.FillEllipse(dotBrush, 26, 14, 4, 4);
            g.FillEllipse(dotBrush, 14, 26, 4, 4);
            g.FillEllipse(dotBrush, 2, 14, 4, 4);

            using var centerBrush = new SolidBrush(accent);
            g.FillEllipse(centerBrush, 12, 12, 8, 8);
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            Win32.DestroyIcon(hIcon);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _currentIcon?.Dispose();
    }
}
