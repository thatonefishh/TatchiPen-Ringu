using System.Diagnostics;
using System.IO;
using TatchiPenRingu.Core;
using TatchiPenRingu.Native;

namespace TatchiPenRingu.Services;

/// <summary>
/// Opens Google Gemini (focusing an already-open Gemini app/window first, otherwise launching the installed
/// Windows Gemini app or https://gemini.google.com) or any custom URL / desktop application configured in the Ring Editor.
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
                bool isGemini = raw.Contains("gemini.google.com", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(windowMatch, "Gemini", StringComparison.OrdinalIgnoreCase);

                // 1. If matching app/window is already open (e.g. Google Gemini desktop app or Gemini browser tab), focus it cleanly!
                string? procHint = isGemini ? "Gemini" : null;
                string? titleHint = !string.IsNullOrWhiteSpace(windowMatch) ? windowMatch : (isGemini ? "Gemini" : null);
                if (!string.IsNullOrWhiteSpace(procHint) || !string.IsNullOrWhiteSpace(titleHint))
                {
                    IntPtr existing = Win32.FindWindowByProcessOrTitle(procHint, titleHint);
                    if (existing != IntPtr.Zero)
                    {
                        if (Win32.IsIconic(existing))
                            Win32.ShowWindow(existing, Win32.SW_RESTORE);
                        Win32.SetForegroundWindow(existing);
                        AppLogger.Info($"Focused existing window for '{titleHint ?? procHint}' (hwnd=0x{existing.ToInt64():X})");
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
                        AppLogger.Info($"Launched installed Gemini app: {geminiExe}");
                        return true;
                    }

                    string geminiLnk = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        "Microsoft", "Windows", "Start Menu", "Programs", "Gemini.lnk");
                    if (File.Exists(geminiLnk))
                    {
                        Process.Start(new ProcessStartInfo(geminiLnk) { UseShellExecute = true });
                        AppLogger.Info($"Launched Gemini Start Menu shortcut: {geminiLnk}");
                        return true;
                    }
                }

                // 3. Fallback: launch URL in default browser or custom executable/file path
                Process.Start(new ProcessStartInfo(raw) { UseShellExecute = true });
                AppLogger.Info($"Launched target: {raw}");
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
