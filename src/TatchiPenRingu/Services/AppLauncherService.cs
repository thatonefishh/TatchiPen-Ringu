using System.Diagnostics;
using System.IO;
using TatchiPenRingu.Core;
using TatchiPenRingu.Native;

namespace TatchiPenRingu.Services;

/// <summary>
/// Opens Google Gemini (focusing an already-open Gemini desktop app/window first, otherwise launching the installed
/// Windows Gemini app or https://gemini.google.com) or any sanitized custom https:// URL / desktop .exe/.lnk path.
/// </summary>
public sealed class AppLauncherService
{
    public const string DefaultGeminiUrl = "https://gemini.google.com";

    public Task<bool> OpenUrlOrAppAsync(string? target, string? windowMatch = null)
    {
        return Task.Run(() =>
        {
            try
            {
                string raw = string.IsNullOrWhiteSpace(target) ? DefaultGeminiUrl : target.Trim();
                if (!InputSanitizer.TryValidateLaunchTarget(raw, out string safeTarget, out string validationError))
                {
                    AppLogger.Warn($"Blocked unsafe launch target '{raw}': {validationError}");
                    return false;
                }

                bool isGemini = safeTarget.Contains("gemini.google.com", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(windowMatch?.Trim(), "Gemini", StringComparison.OrdinalIgnoreCase);

                // 1. Focus an already-open matching app/window (prefers native Gemini.exe before browser title match)
                string? procHint = isGemini ? "Gemini" : null;
                string? titleHint = !string.IsNullOrWhiteSpace(windowMatch) ? windowMatch.Trim() : (isGemini ? "Gemini" : null);
                if (!string.IsNullOrWhiteSpace(procHint) || !string.IsNullOrWhiteSpace(titleHint))
                {
                    IntPtr existing = Win32.FindWindowByProcessOrTitle(procHint, titleHint);
                    if (existing != IntPtr.Zero)
                    {
                        if (Win32.IsIconic(existing))
                            Win32.ShowWindow(existing, Win32.SW_RESTORE);
                        Win32.SetForegroundWindow(existing);
                        AppLogger.Info($"Focused existing window for '{titleHint ?? procHint}'");
                        return true;
                    }
                }

                // 2. For Gemini, prefer the installed native Google Gemini desktop app / Start Menu shortcut if present
                if (isGemini)
                {
                    string geminiExe = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "Google", "Gemini", "Gemini.exe");
                    if (File.Exists(geminiExe))
                    {
                        Process.Start(new ProcessStartInfo(geminiExe) { UseShellExecute = true });
                        AppLogger.Info("Launched installed Gemini app.");
                        return true;
                    }

                    string geminiLnk = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        "Microsoft", "Windows", "Start Menu", "Programs", "Gemini.lnk");
                    if (File.Exists(geminiLnk))
                    {
                        Process.Start(new ProcessStartInfo(geminiLnk) { UseShellExecute = true });
                        AppLogger.Info("Launched Gemini Start Menu shortcut.");
                        return true;
                    }
                }

                // 3. Launch validated https/http URL or verified .exe/.lnk path
                Process.Start(new ProcessStartInfo(safeTarget) { UseShellExecute = true });
                AppLogger.Info($"Launched validated target: {safeTarget}");
                return true;
            }
            catch (Exception ex)
            {
                AppLogger.Error($"OpenUrlOrAppAsync failed for '{target}'", ex);
                return false;
            }
        });
    }
}
