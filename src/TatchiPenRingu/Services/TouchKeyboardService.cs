using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using TatchiPenRingu.Core;
using TatchiPenRingu.Native;

namespace TatchiPenRingu.Services;

public sealed class TouchKeyboardService
{
    private const string TabletTipKeyPath = @"Software\Microsoft\TabletTip\1.7";
    private const string TabTipExePath = @"C:\Program Files\Common Files\microsoft shared\ink\TabTip.exe";

    public async Task<bool> OpenFloatingCompactKeyboardAsync()
    {
        try
        {
            bool needsReload = EnsureCompactFloatingPreferences();
            if (needsReload)
            {
                foreach (var proc in Process.GetProcessesByName("TextInputHost"))
                {
                    try { proc.Kill(); } catch { }
                    finally { proc.Dispose(); }
                }
                await Task.Delay(380).ConfigureAwait(false);
            }

            if (IsDockedKeyboardOpen())
            {
                InvokeTipToggle();
                await Task.Delay(260).ConfigureAwait(false);
            }

            bool toggled = InvokeTipToggle();
            if (!toggled && File.Exists(TabTipExePath))
            {
                Process.Start(new ProcessStartInfo(TabTipExePath) { UseShellExecute = true });
                toggled = true;
            }

            AppLogger.Info($"TouchKeyboardService opened floating compact keyboard (reloaded={needsReload}, success={toggled})");
            return toggled;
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

    public static bool IsDockedKeyboardOpen()
    {
        try
        {
            var pane = (Win32.IFrameworkInputPane)new Win32.FrameworkInputPane();
            try
            {
                pane.Location(out var rect);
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
