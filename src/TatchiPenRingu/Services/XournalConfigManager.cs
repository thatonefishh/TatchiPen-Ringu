using System.IO;
using System.Reflection;
using System.Xml.Linq;
using TatchiPenRingu.Core;

namespace TatchiPenRingu.Services;

public sealed record XournalSetupResult(
    bool Success,
    bool PluginInstalled,
    bool ConfigUpdated,
    string? BackupPath,
    string Message);

public static class XournalConfigManager
{
    private const string BridgePluginName = "TatchiPenRinguBridge";

    public static XournalSetupResult EnsureBridgeInstalledAndEnabled(
        string? customSettingsPath = null,
        string? customPluginsDir = null,
        string? customBackupsDir = null)
    {
        try
        {
            AppPaths.EnsureDirectories();

            var settingsPath = customSettingsPath ?? AppPaths.XournalSettingsFile;
            var pluginsDir = customPluginsDir ?? AppPaths.XournalPluginsDir;
            var backupsDir = customBackupsDir ?? AppPaths.BackupsDir;
            var bridgeDir = Path.Combine(pluginsDir, BridgePluginName);

            Directory.CreateDirectory(bridgeDir);
            Directory.CreateDirectory(backupsDir);

            bool pluginChanged = DeployResourceIfChanged("TatchiPenRingu.Resources.TatchiPenRinguBridge.plugin.ini", Path.Combine(bridgeDir, "plugin.ini"));
            pluginChanged |= DeployResourceIfChanged("TatchiPenRingu.Resources.TatchiPenRinguBridge.main.lua", Path.Combine(bridgeDir, "main.lua"));

            if (!File.Exists(settingsPath))
            {
                AppLogger.Warn($"Xournal++ settings.xml not found at {settingsPath}; plugin deployed and ready.");
                return new XournalSetupResult(true, true, false, null, "Plugin deployed; Xournal++ settings.xml not created yet.");
            }

            var doc = XDocument.Load(settingsPath, LoadOptions.PreserveWhitespace);
            var root = doc.Root;
            if (root is null || root.Name != "settings")
            {
                return new XournalSetupResult(false, true, false, null, "Xournal++ settings.xml has unexpected root; left untouched for safety.");
            }

            var enabledProp = root.Elements("property")
                .FirstOrDefault(e => string.Equals((string?)e.Attribute("name"), "pluginEnabled", StringComparison.Ordinal));
            var disabledProp = root.Elements("property")
                .FirstOrDefault(e => string.Equals((string?)e.Attribute("name"), "pluginDisabled", StringComparison.Ordinal));

            var enabledList = SplitCsv((string?)enabledProp?.Attribute("value"));
            var disabledList = SplitCsv((string?)disabledProp?.Attribute("value"));

            bool needsUpdate = !enabledList.Contains(BridgePluginName, StringComparer.Ordinal)
                               || disabledList.Contains(BridgePluginName, StringComparer.Ordinal)
                               || enabledList.Contains("SakiWaBridge", StringComparer.Ordinal);

            if (!needsUpdate)
            {
                AppLogger.Info($"Xournal++ bridge verified OK (plugin updated={pluginChanged}, config already enabled).");
                return new XournalSetupResult(true, true, false, GetLatestBackupPath(backupsDir), "TatchiPenRinguBridge plugin active and enabled.");
            }

            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var backupPath = Path.Combine(backupsDir, $"settings.xml.{stamp}.bak");
            File.Copy(settingsPath, backupPath, overwrite: true);
            AppLogger.Info($"Created Xournal++ settings backup: {backupPath}");

            enabledList.RemoveAll(x => string.Equals(x, "SakiWaBridge", StringComparison.Ordinal));
            if (!enabledList.Contains(BridgePluginName, StringComparer.Ordinal))
                enabledList.Add(BridgePluginName);
            disabledList.RemoveAll(x => string.Equals(x, BridgePluginName, StringComparison.Ordinal));

            if (enabledProp is not null)
            {
                enabledProp.SetAttributeValue("value", string.Join(",", enabledList));
            }
            else
            {
                root.Add(new XElement("property",
                    new XAttribute("name", "pluginEnabled"),
                    new XAttribute("value", string.Join(",", enabledList))));
            }

            if (disabledProp is not null)
            {
                disabledProp.SetAttributeValue("value", string.Join(",", disabledList));
            }

            var tmpPath = settingsPath + ".tatchipen.tmp";
            doc.Save(tmpPath, SaveOptions.DisableFormatting);

            var verifyDoc = XDocument.Load(tmpPath);
            if (verifyDoc.Root?.Name != "settings")
            {
                File.Delete(tmpPath);
                throw new InvalidDataException("Verification of temporary settings.xml failed.");
            }

            File.Move(tmpPath, settingsPath, overwrite: true);
            AppLogger.Info($"Atomically enabled {BridgePluginName} in {settingsPath}");

            return new XournalSetupResult(true, true, true, backupPath, "Backup created and TatchiPenRinguBridge enabled in Xournal++.");
        }
        catch (Exception ex)
        {
            AppLogger.Error("EnsureBridgeInstalledAndEnabled failed", ex);
            return new XournalSetupResult(false, false, false, null, $"Setup error: {ex.Message}");
        }
    }

    public static string? GetLatestBackupPath(string? customBackupsDir = null)
    {
        var dir = customBackupsDir ?? AppPaths.BackupsDir;
        if (!Directory.Exists(dir)) return null;
        return Directory.GetFiles(dir, "settings.xml.*.bak")
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
    }

    private static List<string> SplitCsv(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return [];
        return value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }

    private static bool DeployResourceIfChanged(string resourceName, string targetPath)
    {
        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream(resourceName)
            ?? throw new FileNotFoundException($"Embedded resource not found: {resourceName}");
        using var reader = new StreamReader(stream);
        var content = reader.ReadToEnd();

        if (File.Exists(targetPath) && string.Equals(File.ReadAllText(targetPath), content, StringComparison.Ordinal))
        {
            return false;
        }

        var tmp = targetPath + ".tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, targetPath, overwrite: true);
        return true;
    }
}
