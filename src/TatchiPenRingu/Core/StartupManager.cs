using System.IO;
using Microsoft.Win32;

namespace TatchiPenRingu.Core;

public static class StartupManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "TatchiPenRingu";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var val = key?.GetValue(ValueName) as string;
            return !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public static string? GetRegisteredCommand()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(ValueName) as string;
        }
        catch
        {
            return null;
        }
    }

    public static bool SetEnabled(bool enable, string? exePathOverride = null)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key is null) return false;

            if (enable)
            {
                var currentExe = Environment.ProcessPath;
                var exePath = exePathOverride
                    ?? (!string.IsNullOrWhiteSpace(currentExe) && File.Exists(currentExe)
                        ? currentExe
                        : AppPaths.InstalledExePath);
                if (string.IsNullOrWhiteSpace(exePath)) return false;

                key.SetValue(ValueName, $"\"{exePath}\" --minimized", RegistryValueKind.String);
                AppLogger.Info($"Startup enabled: \"{exePath}\" --minimized");
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                AppLogger.Info("Startup disabled");
            }

            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to update Windows startup entry", ex);
            return false;
        }
    }
}
