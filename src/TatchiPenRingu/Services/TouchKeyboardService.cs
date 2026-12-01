using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using TatchiPenRingu.Core;
using TatchiPenRingu.Native;

namespace TatchiPenRingu.Services;

public enum TouchKeyboardVisualState
{
    Closed,
    FloatingCompact,
    Docked
}

public sealed class TouchKeyboardService
{
    private const string TabletTipKeyPath = @"Software\Microsoft\TabletTip\1.7";
    private const string TabTipExePath = @"C:\Program Files\Common Files\microsoft shared\ink\TabTip.exe";

    public async Task<bool> OpenFloatingCompactKeyboardAsync()
    {
        try
        {
            var initialState = GetKeyboardVisualState();
            bool needsReload = EnsureCompactFloatingPreferences();

            // If it is ALREADY open in Floating Compact mode and preferences were already set, keep it open!
            if (initialState == TouchKeyboardVisualState.FloatingCompact && !needsReload)
            {
                AppLogger.Info("TouchKeyboardService: floating compact keyboard is already open.");
                return true;
            }

            if (needsReload || initialState == TouchKeyboardVisualState.Docked)
            {
                // Close docked pane first if open, then restart TextInputHost so Windows reloads Floating Compact prefs cleanly
                if (initialState == TouchKeyboardVisualState.Docked)
                {
                    InvokeTipToggle();
                    await Task.Delay(220).ConfigureAwait(false);
                }

                foreach (var proc in Process.GetProcessesByName("TextInputHost"))
                {
                    try { proc.Kill(); } catch { }
                    finally { proc.Dispose(); }
                }

                // Wait for Windows shell to respawn TextInputHost or launch TabTip cleanly
                await Task.Delay(520).ConfigureAwait(false);
            }

            // Ensure TabTip is running so ITipInvocation COM server responds reliably
            EnsureTabTipRunning();

            for (int attempt = 0; attempt < 3; attempt++)
            {
                var cur = GetKeyboardVisualState();
                if (cur == TouchKeyboardVisualState.FloatingCompact)
                {
                    AppLogger.Info($"TouchKeyboardService verified floating compact keyboard open (attempt={attempt}, reloaded={needsReload}).");
                    return true;
                }

                bool toggled = InvokeTipToggle();
                await Task.Delay(attempt == 0 ? 240 : 340).ConfigureAwait(false);

                cur = GetKeyboardVisualState();
                if (cur != TouchKeyboardVisualState.Closed)
                {
                    AppLogger.Info($"TouchKeyboardService opened keyboard (state={cur}, attempt={attempt + 1}, reloaded={needsReload}).");
                    return true;
                }

                if (!toggled && File.Exists(TabTipExePath))
                {
                    try { Process.Start(new ProcessStartInfo(TabTipExePath) { UseShellExecute = true }); } catch { }
                    await Task.Delay(320).ConfigureAwait(false);
                }
            }

            AppLogger.Warn("TouchKeyboardService could not confirm keyboard open via IFrameworkInputPane.");
            return false;
        }
        catch (Exception ex)
        {
            AppLogger.Error("OpenFloatingCompactKeyboardAsync failed", ex);
            return false;
        }
    }

    public static bool EnsureCompactFloatingPreferences()
    {
        bool changed = false;
        using var key = Registry.CurrentUser.CreateSubKey(TabletTipKeyPath, writable: true);
        if (key is null) return false;

        changed |= SetDwordIfDifferent(key, "EdgeTargetDockedState", 0);
        changed |= SetDwordIfDifferent(key, "KeyboardLayoutPreference", 3);
        changed |= SetDwordIfDifferent(key, "KeyboardPenLayoutPreference", 3);
        changed |= SetDwordIfDifferent(key, "LastUsedModalityWasHandwriting", 0);
        changed |= SetDwordIfDifferent(key, "EnableDesktopModeAutoInvoke", 1);

        return changed;
    }

    public static TouchKeyboardVisualState GetKeyboardVisualState()
    {
        if (!TryGetKeyboardRect(out var rect))
            return TouchKeyboardVisualState.Closed;

        int width = rect.Right - rect.Left;
        int height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0)
            return TouchKeyboardVisualState.Closed;

        int screenW = Math.Max(640, Win32.GetSystemMetrics(0)); // SM_CXSCREEN
        // Docked keyboard spans >= 75% of screen width; Floating Compact is ~420-560px wide
        return width >= (int)(screenW * 0.72)
            ? TouchKeyboardVisualState.Docked
            : TouchKeyboardVisualState.FloatingCompact;
    }

    public static bool TryGetKeyboardRect(out Win32.RECT rect)
    {
        rect = default;
        try
        {
            var pane = (Win32.IFrameworkInputPane)new Win32.FrameworkInputPane();
            try
            {
                pane.Location(out rect);
                return rect.Width > 0 && rect.Height > 0;
            }
            finally
            {
                Marshal.ReleaseComObject(pane);
            }
        }
        catch
        {
            return false;
        }
    }

    private static void EnsureTabTipRunning()
    {
        try
        {
            if (Process.GetProcessesByName("TabTip").Length == 0 && File.Exists(TabTipExePath))
            {
                Process.Start(new ProcessStartInfo(TabTipExePath) { UseShellExecute = true });
                Thread.Sleep(180);
            }
        }
        catch { }
    }

    private static bool InvokeTipToggle()
    {
        bool success = false;
        var thread = new Thread(() =>
        {
            try
            {
                var host = (Win32.ITipInvocation)new Win32.UIHostNoLaunch();
                try
                {
                    host.Toggle(Win32.GetDesktopWindow());
                    success = true;
                }
                finally
                {
                    Marshal.ReleaseComObject(host);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"ITipInvocation.Toggle failed: {ex.Message}");
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(2000);
        return success;
    }

    private static bool SetDwordIfDifferent(RegistryKey key, string name, int desired)
    {
        var current = key.GetValue(name);
        if (current is int curInt && curInt == desired) return false;
        key.SetValue(name, desired, RegistryValueKind.DWord);
        return true;
    }
}
