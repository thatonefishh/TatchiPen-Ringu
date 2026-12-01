using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TatchiPenRingu.Core;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AppActivationMode
{
    XournalOnly,
    AllowedAppsOnly,
    Everywhere
}

public sealed class AppSettings
{
    // Startup & Triggers
    public bool StartWithWindows { get; set; } = true;
    public bool TriggersEnabled { get; set; } = true;
    public bool AllowMouseDoubleRightClick { get; set; } = true;
    public bool EnableFallbackHotkey { get; set; } = true; // Ctrl+Alt+Space
    public bool AutoOpenCompactKeyboardOnText { get; set; } = true;
    public bool AutoCheckUpdatesOnStartup { get; set; } = true;

    // Per-App Activation
    public AppActivationMode ActivationMode { get; set; } = AppActivationMode.XournalOnly;
    public List<string> AllowedProcessNames { get; set; } = ["xournalpp"];

    // Trigger Sensitivity
    public int DoubleTapWindowMs { get; set; } = 320;
    public int HoverHoldArmWindowMs { get; set; } = 500;
    public int SubRingHoverDelayMs { get; set; } = 100;

    // Appearance & Animations
    public double RingScale { get; set; } = 1.0;
    public double RingOpacity { get; set; } = 0.96;
    public string ThemeAccentHex { get; set; } = "#00C8A8";
    public bool ShowTooltips { get; set; } = true;
    public double AnimationSpeed { get; set; } = 1.0; // 0.6 (relaxed) .. 1.6 (snappy)
    public bool ReducedMotion { get; set; } = false;
    public bool MagneticPullEnabled { get; set; } = true;
    public double MagneticPullStrength { get; set; } = 0.75; // 0.0 .. 1.0

    // Hardware Touchscreen Palm Guard State
    public string? TouchScreenInstanceId { get; set; }
    public bool TouchLockWasActive { get; set; } = false;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true
    };

    public bool IsProcessAllowed(string? processName)
    {
        if (ActivationMode == AppActivationMode.Everywhere)
            return true;

        if (string.IsNullOrWhiteSpace(processName))
            return false;

        if (ActivationMode == AppActivationMode.XournalOnly)
            return processName.Equals("xournalpp", StringComparison.OrdinalIgnoreCase);

        return AllowedProcessNames.Any(p =>
            !string.IsNullOrWhiteSpace(p) &&
            p.Trim().TrimEnd('.', 'e', 'x', 'E', 'X').Length > 0 &&
            NormalizeProcName(p).Equals(NormalizeProcName(processName), StringComparison.OrdinalIgnoreCase));
    }

    public static string NormalizeProcName(string name)
    {
        var trimmed = name.Trim();
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^4];
        return trimmed;
    }

    public static AppSettings Load()
    {
        try
        {
            AppPaths.EnsureDirectories();
            if (!File.Exists(AppPaths.SettingsFile))
                return new AppSettings();

            var json = File.ReadAllText(AppPaths.SettingsFile);
            var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOpts) ?? new AppSettings();
            if (loaded.AllowedProcessNames is null || loaded.AllowedProcessNames.Count == 0)
                loaded.AllowedProcessNames = ["xournalpp"];
            return loaded;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to load settings.json; using defaults", ex);
            return new AppSettings();
        }
    }

    public void Save()
    {
        try
        {
            AppPaths.EnsureDirectories();
            var tmp = AppPaths.SettingsFile + ".tmp";
            var json = JsonSerializer.Serialize(this, JsonOpts);
            File.WriteAllText(tmp, json);
            File.Move(tmp, AppPaths.SettingsFile, overwrite: true);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to save settings.json", ex);
        }
    }
}
