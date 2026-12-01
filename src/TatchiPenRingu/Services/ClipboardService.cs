using TatchiPenRingu.Core;
using TatchiPenRingu.Native;

namespace TatchiPenRingu.Services;

public sealed class ClipboardService
{
    public async Task<bool> OpenClipboardHistoryAsync(IntPtr restoreFocusHwnd)
    {
        try
        {
            if (restoreFocusHwnd != IntPtr.Zero && Win32.IsWindow(restoreFocusHwnd) && Win32.IsWindowVisible(restoreFocusHwnd))
            {
                Win32.SetForegroundWindow(restoreFocusHwnd);
            }

            await Task.Delay(45).ConfigureAwait(false);
            bool ok = KeyboardSender.SendKeyChord((ushort)'V', win: true);
            AppLogger.Info($"Opened Windows Clipboard History (Win+V): {ok}");
            return ok;
        }
        catch (Exception ex)
        {
            AppLogger.Error("OpenClipboardHistoryAsync failed", ex);
            return false;
        }
    }
}
