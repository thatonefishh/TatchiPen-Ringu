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
            return items;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to load ring-layout.json; using defaults", ex);
            return DefaultRingLayout.CreateDefaultItems();
        }
    }

    public static void Save(List<RingMainItem> items, string? customPath = null)
    {
        var path = customPath ?? AppPaths.RingLayoutFile;
        try
        {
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
