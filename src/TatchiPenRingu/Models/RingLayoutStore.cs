using System.IO;
using System.Text.Json;
using TatchiPenRingu.Core;

namespace TatchiPenRingu.Models;

public static class RingLayoutStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true
    };

    public static List<RingMainItem> Load(string? customPath = null)
    {
        var path = customPath ?? AppPaths.RingLayoutFile;
        try
        {
            if (!File.Exists(path))
                return DefaultRingLayout.CreateDefaultItems();

            var json = File.ReadAllText(path);
            var items = JsonSerializer.Deserialize<List<RingMainItem>>(json, JsonOpts);
            if (items is null || items.Count == 0)
                return DefaultRingLayout.CreateDefaultItems();

            SanitizeLayout(items);
            return items;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to load ring-layout.json; using defaults", ex);
            return DefaultRingLayout.CreateDefaultItems();
        }
    }

    public static bool ValidateLayout(List<RingMainItem> items, out string error)
    {
        error = "";
        if (items is null || items.Count < 3 || items.Count > 14)
        {
            error = "Ring layout must contain between 3 and 14 main slices.";
            return false;
        }

        for (int i = 0; i < items.Count; i++)
        {
            var m = items[i];
            if (!InputSanitizer.TryValidateRingAction(m.DirectAction, out var err))
            {
                error = $"Slice #{i + 1} ('{m.Label}'): {err}";
                return false;
            }

            for (int j = 0; j < m.SubItems.Count; j++)
            {
                var s = m.SubItems[j];
                if (!InputSanitizer.TryValidateRingAction(s.Action, out var subErr))
                {
                    error = $"Slice '{m.Label}' -> Sub-Item #{j + 1} ('{s.Label}'): {subErr}";
                    return false;
                }
            }
        }
        return true;
    }

    public static void SanitizeLayout(List<RingMainItem> items)
    {
        foreach (var m in items)
        {
            m.Label = InputSanitizer.SanitizeLabel(m.Label, "Action", 36);
            m.SubLabel = string.IsNullOrWhiteSpace(m.SubLabel) ? null : InputSanitizer.SanitizeLabel(m.SubLabel, "", 48);
            m.AccentHex = InputSanitizer.SanitizeHexColor(m.AccentHex, "#00C8A8");
            m.SubItems ??= [];
            SanitizeAction(m.DirectAction);

            foreach (var s in m.SubItems)
            {
                s.Label = InputSanitizer.SanitizeLabel(s.Label, "Sub Action", 36);
                if (!string.IsNullOrWhiteSpace(s.SwatchHex))
                    s.SwatchHex = InputSanitizer.SanitizeHexColor(s.SwatchHex, "#00C8A8");
                if (!string.IsNullOrWhiteSpace(s.AccentHex))
                    s.AccentHex = InputSanitizer.SanitizeHexColor(s.AccentHex, m.AccentHex);
                SanitizeAction(s.Action);
            }
        }
    }

    private static void SanitizeAction(RingAction action)
    {
        if (action.Kind == RingActionKind.OpenUrlOrApp &&
            !InputSanitizer.TryValidateLaunchTarget(action.UrlOrApp, out _, out _))
        {
            AppLogger.Warn($"Sanitized unsafe OpenUrlOrApp target '{action.UrlOrApp}' -> reset to safe default.");
            action.UrlOrApp = "https://gemini.google.com";
        }
        else if (action.Kind is RingActionKind.XournalCommand or RingActionKind.TextToolWithOptionalKeyboard &&
                 !InputSanitizer.TryValidateXournalCommand(action.Command, action.Arg1, action.Arg2, out _))
        {
            AppLogger.Warn($"Sanitized invalid Xournal++ command '{action.Command}' -> reset to 'pen'.");
            action.Command = "pen";
            action.Arg1 = "";
            action.Arg2 = "";
        }
    }

    public static void Save(List<RingMainItem> items, string? customPath = null)
    {
        var path = customPath ?? AppPaths.RingLayoutFile;
        try
        {
            SanitizeLayout(items);
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(items, JsonOpts));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to save ring-layout.json", ex);
        }
    }

    public static List<RingMainItem> ResetToDefaults(string? customPath = null)
    {
        var defaults = DefaultRingLayout.CreateDefaultItems();
        Save(defaults, customPath);
        return defaults;
    }
}
