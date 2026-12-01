using System.Runtime.InteropServices;
using TatchiPenRingu.Core;

namespace TatchiPenRingu.Native;

public readonly record struct ParsedShortcut(ushort Key, bool Ctrl, bool Shift, bool Alt, bool Win);

public static class KeyboardSender
{
    private static readonly ushort[] AllModifiers =
    [
        Win32.VK_LCONTROL, Win32.VK_RCONTROL,
        Win32.VK_LSHIFT, Win32.VK_RSHIFT,
        Win32.VK_LMENU, Win32.VK_RMENU,
        Win32.VK_LWIN, Win32.VK_RWIN
    ];

    public static void ReleaseAllHeldModifiers()
    {
        var ups = new List<Win32.INPUT>();
        foreach (var vk in AllModifiers)
        {
            if (Win32.IsKeyDown(vk))
            {
                ups.Add(MakeKeyInput(vk, keyUp: true));
            }
        }

        if (ups.Count > 0)
        {
            Win32.SendInput((uint)ups.Count, ups.ToArray(), Marshal.SizeOf<Win32.INPUT>());
        }
    }

    public static bool TryParseShortcut(string? shortcutText, out ParsedShortcut parsed)
    {
        parsed = default;
        if (string.IsNullOrWhiteSpace(shortcutText)) return false;

        bool ctrl = false, shift = false, alt = false, win = false;
        ushort key = 0;

        var tokens = shortcutText.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var raw in tokens)
        {
            var t = raw.ToUpperInvariant();
            switch (t)
            {
                case "CTRL":
                case "CONTROL":
                    ctrl = true;
                    break;
                case "SHIFT":
                    shift = true;
                    break;
                case "ALT":
                    alt = true;
                    break;
                case "WIN":
                case "META":
                case "SUPER":
                    win = true;
                    break;
                default:
                    if (!TryMapKeyToken(t, out key)) return false;
                    break;
            }
        }

        if (key == 0) return false;
        parsed = new ParsedShortcut(key, ctrl, shift, alt, win);
        return true;
    }

    public static bool SendShortcutString(string shortcutText)
    {
        if (!TryParseShortcut(shortcutText, out var parsed))
        {
            AppLogger.Warn($"Invalid custom shortcut string: '{shortcutText}'");
            return false;
        }
        return SendKeyChord(parsed.Key, parsed.Ctrl, parsed.Shift, parsed.Alt, parsed.Win);
    }

    public static bool SendKeyChord(ushort key, bool ctrl = false, bool shift = false, bool alt = false, bool win = false)
    {
        try
        {
            ReleaseAllHeldModifiers();

            var inputs = new List<Win32.INPUT>();
            if (win) inputs.Add(MakeKeyInput(Win32.VK_LWIN, keyUp: false));
            if (ctrl) inputs.Add(MakeKeyInput(Win32.VK_LCONTROL, keyUp: false));
            if (alt) inputs.Add(MakeKeyInput(Win32.VK_LMENU, keyUp: false));
            if (shift) inputs.Add(MakeKeyInput(Win32.VK_LSHIFT, keyUp: false));

            inputs.Add(MakeKeyInput(key, keyUp: false));
            inputs.Add(MakeKeyInput(key, keyUp: true));

            if (shift) inputs.Add(MakeKeyInput(Win32.VK_LSHIFT, keyUp: true));
            if (alt) inputs.Add(MakeKeyInput(Win32.VK_LMENU, keyUp: true));
            if (ctrl) inputs.Add(MakeKeyInput(Win32.VK_LCONTROL, keyUp: true));
            if (win) inputs.Add(MakeKeyInput(Win32.VK_LWIN, keyUp: true));

            var arr = inputs.ToArray();
            uint sent = Win32.SendInput((uint)arr.Length, arr, Marshal.SizeOf<Win32.INPUT>());
            return sent == arr.Length;
        }
        catch (Exception ex)
        {
            AppLogger.Error("SendKeyChord failed", ex);
            ReleaseAllHeldModifiers();
            return false;
        }
    }

    public static void ReplaySyntheticRightDown(int screenX, int screenY)
    {
        var inp = MakeMouseInput(screenX, screenY, Win32.MOUSEEVENTF_RIGHTDOWN);
        Win32.INPUT[] arr = [inp];
        Win32.SendInput(1, arr, Marshal.SizeOf<Win32.INPUT>());
    }

    public static void ReplaySyntheticRightClick(int screenX, int screenY)
    {
        var down = MakeMouseInput(screenX, screenY, Win32.MOUSEEVENTF_RIGHTDOWN);
        var up = MakeMouseInput(screenX, screenY, Win32.MOUSEEVENTF_RIGHTUP);
        Win32.INPUT[] arr = [down, up];
        Win32.SendInput(2, arr, Marshal.SizeOf<Win32.INPUT>());
    }

    private static bool TryMapKeyToken(string token, out ushort vk)
    {
        vk = 0;
        if (token.Length == 1)
        {
            char c = token[0];
            if (c is >= 'A' and <= 'Z' or >= '0' and <= '9')
            {
                vk = c;
                return true;
            }
        }

        if (token.StartsWith('F') && int.TryParse(token[1..], out int fNum) && fNum is >= 1 and <= 24)
        {
            vk = (ushort)(Win32.VK_F1 + (fNum - 1));
            return true;
        }

        vk = token switch
        {
            "SPACE" => Win32.VK_SPACE,
            "ENTER" or "RETURN" => Win32.VK_RETURN,
            "TAB" => Win32.VK_TAB,
            "ESC" or "ESCAPE" => Win32.VK_ESCAPE,
            "BACKSPACE" or "BACK" => Win32.VK_BACK,
            "DEL" or "DELETE" => Win32.VK_DELETE,
            "INS" or "INSERT" => Win32.VK_INSERT,
            "HOME" => Win32.VK_HOME,
            "END" => Win32.VK_END,
            "PGUP" or "PAGEUP" => Win32.VK_PRIOR,
            "PGDN" or "PAGEDOWN" => Win32.VK_NEXT,
            "LEFT" => Win32.VK_LEFT,
            "UP" => Win32.VK_UP,
            "RIGHT" => Win32.VK_RIGHT,
            "DOWN" => Win32.VK_DOWN,
            "PLUS" or "=" => 0xBB,
            "MINUS" or "-" => 0xBD,
            _ => 0
        };
        return vk != 0;
    }

    private static Win32.INPUT MakeMouseInput(int screenX, int screenY, uint buttonFlag)
    {
        int vx = Win32.GetSystemMetrics(Win32.SM_XVIRTUALSCREEN);
        int vy = Win32.GetSystemMetrics(Win32.SM_YVIRTUALSCREEN);
        int vw = Math.Max(1, Win32.GetSystemMetrics(Win32.SM_CXVIRTUALSCREEN));
        int vh = Math.Max(1, Win32.GetSystemMetrics(Win32.SM_CYVIRTUALSCREEN));

        int absX = (int)Math.Round(((screenX - vx) * 65535.0) / Math.Max(1, vw - 1));
        int absY = (int)Math.Round(((screenY - vy) * 65535.0) / Math.Max(1, vh - 1));

        return new Win32.INPUT
        {
            type = Win32.INPUT_MOUSE,
            u = new Win32.InputUnion
            {
                mi = new Win32.MOUSEINPUT
                {
                    dx = absX,
                    dy = absY,
                    dwFlags = Win32.MOUSEEVENTF_MOVE | Win32.MOUSEEVENTF_ABSOLUTE | Win32.MOUSEEVENTF_VIRTUALDESK | buttonFlag,
                    dwExtraInfo = new UIntPtr(Win32.RINGU_SYNTHETIC_EXTRA)
                }
            }
        };
    }

    private static Win32.INPUT MakeKeyInput(ushort vk, bool keyUp)
    {
        // Include hardware scan code via MapVirtualKey so GTK3/GDK3 handles chords reliably in English & Hebrew layouts
        ushort scan = (ushort)Win32.MapVirtualKey(vk, 0);
        uint flags = keyUp ? Win32.KEYEVENTF_KEYUP : 0;
        if (vk is Win32.VK_LWIN or Win32.VK_RWIN or Win32.VK_DELETE or Win32.VK_INSERT
            or Win32.VK_HOME or Win32.VK_END or Win32.VK_PRIOR or Win32.VK_NEXT
            or Win32.VK_LEFT or Win32.VK_UP or Win32.VK_RIGHT or Win32.VK_DOWN
            or Win32.VK_RCONTROL or Win32.VK_RMENU)
        {
            flags |= Win32.KEYEVENTF_EXTENDEDKEY;
        }

        return new Win32.INPUT
        {
            type = Win32.INPUT_KEYBOARD,
            u = new Win32.InputUnion
            {
                ki = new Win32.KEYBDINPUT
                {
                    wVk = vk,
                    wScan = scan,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = new UIntPtr(Win32.RINGU_SYNTHETIC_EXTRA)
                }
            }
        };
    }
}
