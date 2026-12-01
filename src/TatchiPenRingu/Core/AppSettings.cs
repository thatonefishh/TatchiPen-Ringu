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

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum StylusTriggerButton
{
    FirstBarrelButton,   // Front/lower barrel button (default: HID 0x44 BarrelSwitch, or auto-detected usage)
    BackEraserButton,    // Back/upper eraser button (HID 0x45 Eraser / 0x3C Invert / 0x5A SecondaryBarrel)
    BothButtons,         // Both barrel buttons pressed together
    AnyBarrelButton      // Either primary (0x44) or secondary (0x5A) barrel button
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum StylusTriggerGesture
{
    HoverShortPress,     // Default: short press & release while hovering (Tip=0); tip contact cancels so right-click/writing stay 100% intact
    HoverHold,           // Press & hold while hovering for HoldTriggerMs
    HoverDoubleTap,      // Quickly double-tap the button while hovering
    DoubleRightClick     // Legacy/mouse double right-click
}

public sealed class AppSettings
{
    // Startup & Triggers
    public bool StartWithWindows { get; set; } = true;
    public bool TriggersEnabled { get; set; } = true;
    public StylusTriggerButton TriggerButton { get; set; } = StylusTriggerButton.FirstBarrelButton;
    public StylusTriggerGesture TriggerGesture { get; set; } = StylusTriggerGesture.HoverShortPress;
    public ushort FirstButtonHidUsage { get; set; } = 0x44; // Default HP MPP 2.0 BarrelSwitch (auto-calibratable via Live Tester)
    public bool AllowMouseDoubleRightClick { get; set; } = true;
    public bool EnableFallbackHotkey { get; set; } = true; // Ctrl+Alt+Space
    public bool AutoOpenCompactKeyboardOnText { get; set; } = true;
    public bool AutoCheckUpdatesOnStartup { get; set; } = true;

    // Per-App Activation
    public AppActivationMode ActivationMode { get; set; } = AppActivationMode.XournalOnly;
    public List<string> AllowedProcessNames { get; set; } = ["xournalpp"];

    // Trigger Sensitivity
    public int HoverShortPressMaxMs { get; set; } = 420;
    public int HoldTriggerMs { get; set; } = 220;
    public int DoubleTapWindowMs { get; set; } = 360;
    public int HoverHoldArmWindowMs { get; set; } = 480;
    public int SubRingHoverDelayMs { get; set; } = 90;

    // Appearance & Animations
    public double RingScale { get; set; } = 1.0;
    public double RingOpacity { get; set; } = 0.96;
    public string ThemeAccentHex { get; set; } = "#00C8A8";
    public bool ShowTooltips { get; set; } = true;
    public double AnimationSpeed { get; set; } = 1.0;
    public bool ReducedMotion { get; set; } = false;
    public bool MagneticPullEnabled { get; set; } = true;
    public double MagneticPullStrength { get; set; } = 0.78;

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
            if (loaded.FirstButtonHidUsage == 0)
                loaded.FirstButtonHidUsage = 0x44;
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
