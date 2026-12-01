using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using TatchiPenRingu.Core;

namespace TatchiPenRingu.Services;

public sealed record UpdateCheckResult(
    bool Success,
    bool UpdateAvailable,
    string CurrentVersion,
    string LatestVersion,
    string? DownloadUrl,
    string? InstallerUrl,
    string? ChecksumUrl,
    string? ReleaseNotes,
    string? ReleasePageUrl,
    string Message);

public sealed record UpdateApplyResult(bool Success, string Message, bool RequiresRestart);

/// <summary>
/// Safe GitHub Releases auto-updater for TatchiPen Ringu (thatonefishh/TatchiPen-Ringu).
/// Verifies SHA-256 checksums, validates --healthcheck before and after atomic swap, backs up the existing install,
/// and automatically rolls back if an updated version fails to start.
/// </summary>
public sealed class AutoUpdateService
{
    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(AppPaths.AppInternalName, AppPaths.CurrentVersion));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        string apiUrl = $"https://api.github.com/repos/{AppPaths.GitHubOwner}/{AppPaths.GitHubRepo}/releases/latest";
        try
        {
            using var resp = await Http.GetAsync(apiUrl, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(
                    false, false, AppPaths.CurrentVersion, AppPaths.CurrentVersion,
                    null, null, null, null, $"{AppPaths.GitHubRepoUrl}/releases",
                    $"Could not check GitHub Releases (HTTP {(int)resp.StatusCode}).");
            }

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseGitHubReleaseJson(json, AppPaths.CurrentVersion);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Update check failed: {ex.Message}");
            return new UpdateCheckResult(
                false, false, AppPaths.CurrentVersion, AppPaths.CurrentVersion,
                null, null, null, null, $"{AppPaths.GitHubRepoUrl}/releases",
                $"Update check unavailable: {ex.Message}");
        }
    }

    public static UpdateCheckResult ParseGitHubReleaseJson(string json, string currentVersion)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        string tagName = root.TryGetProperty("tag_name", out var tagEl) ? (tagEl.GetString() ?? currentVersion) : currentVersion;
        string latest = NormalizeVersion(tagName);
        string notes = root.TryGetProperty("body", out var bodyEl) ? (bodyEl.GetString() ?? "") : "";
        string htmlUrl = root.TryGetProperty("html_url", out var urlEl) ? (urlEl.GetString() ?? "") : "";

        string? zipUrl = null;
        string? setupUrl = null;
        string? shaUrl = null;
        if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assetsEl.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                var dl = asset.TryGetProperty("browser_download_url", out var dEl) ? dEl.GetString() : null;
                if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && name.Contains("TatchiPenRingu", StringComparison.OrdinalIgnoreCase))
                {
                    zipUrl = dl;
                }
                else if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && name.Contains("Setup", StringComparison.OrdinalIgnoreCase))
                {
                    setupUrl = dl;
                }
                else if (name.Contains("sha256", StringComparison.OrdinalIgnoreCase))
                {
                    shaUrl = dl;
                }
            }
        }

        bool isNewer = IsNewerVersion(latest, currentVersion);
        string msg = isNewer
            ? $"Update v{latest} is available (installed: v{currentVersion})."
            : $"{AppPaths.AppDisplayName} v{currentVersion} is up to date.";

        return new UpdateCheckResult(true, isNewer, currentVersion, latest, zipUrl, setupUrl, shaUrl, notes, htmlUrl, msg);
    }

    public static bool IsNewerVersion(string candidate, string current)
    {
        if (Version.TryParse(NormalizeVersion(candidate), out var vCand) &&
            Version.TryParse(NormalizeVersion(current), out var vCur))
        {
            return vCand > vCur;
        }
        return false;
    }

    public static string NormalizeVersion(string v)
    {
        v = v.Trim().TrimStart('v', 'V');
        int dash = v.IndexOf('-');
        if (dash > 0) v = v[..dash];
        var parts = v.Split('.');
        if (parts.Length == 2) v += ".0";
        return v;
    }

    public async Task<UpdateApplyResult> DownloadStageAndLaunchUpdaterAsync(
        UpdateCheckResult check,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        if (!check.UpdateAvailable || (string.IsNullOrWhiteSpace(check.DownloadUrl) && string.IsNullOrWhiteSpace(check.InstallerUrl)))
        {
            return new UpdateApplyResult(false, "No downloadable update package found.", false);
        }

        try
        {
            AppPaths.EnsureDirectories();

            // Prefer zip + pre-swap healthcheck + full backup & automatic rollback
            if (!string.IsNullOrWhiteSpace(check.DownloadUrl))
            {
                string stagingDir = Path.Combine(AppPaths.UpdateDir, "staging");
                string zipName = Path.GetFileName(new Uri(check.DownloadUrl).LocalPath);
                string zipPath = Path.Combine(AppPaths.UpdateDir, zipName);

                if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, recursive: true);
                Directory.CreateDirectory(stagingDir);

                progress?.Report($"Downloading {AppPaths.AppDisplayName} v{check.LatestVersion}...");
                using (var resp = await Http.GetAsync(check.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                {
                    resp.EnsureSuccessStatusCode();
                    await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    await using var dst = File.Create(zipPath);
                    await src.CopyToAsync(dst, ct).ConfigureAwait(false);
                }

                if (!string.IsNullOrWhiteSpace(check.ChecksumUrl))
                {
                    progress?.Report("Verifying SHA-256 checksum...");
                    var expectedContent = await Http.GetStringAsync(check.ChecksumUrl, ct).ConfigureAwait(false);
                    var actualSha = ComputeSha256Hex(zipPath);
                    if (!VerifyChecksumManifest(expectedContent, zipName, actualSha))
                    {
                        File.Delete(zipPath);
                        return new UpdateApplyResult(false, "SHA-256 verification failed! Update aborted safely.", false);
                    }
                }

                progress?.Report("Extracting and validating update package...");
                ZipFile.ExtractToDirectory(zipPath, stagingDir, overwriteFiles: true);

                string stagedExe = FindStagedExecutable(stagingDir)
                    ?? throw new InvalidDataException("Update package does not contain TatchiPenRingu.exe.");

                progress?.Report("Running pre-swap healthcheck...");
                if (!await RunHealthcheckAsync(stagedExe, ct).ConfigureAwait(false))
                {
                    Directory.Delete(stagingDir, recursive: true);
                    return new UpdateApplyResult(false, "Staged update failed healthcheck; current installation was not modified.", false);
                }

                string installDir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppPaths.InstallDir;
                string backupDir = Path.Combine(AppPaths.UpdateDir, "backup", $"{AppPaths.CurrentVersion}-{DateTime.Now:yyyyMMdd-HHmmss}");
                string scriptPath = Path.Combine(AppPaths.UpdateDir, "apply_update.ps1");

                WriteAtomicSwapWithRollbackScript(
                    scriptPath,
                    currentPid: Environment.ProcessId,
                    stagedDir: Path.GetDirectoryName(stagedExe)!,
                    installDir: installDir,
                    backupDir: backupDir);

                progress?.Report("Applying update with automatic rollback protection...");
                Process.Start(new ProcessStartInfo("powershell.exe",
                    $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                });

                AppLogger.Info($"Launched safe update helper script for v{check.LatestVersion}");
                return new UpdateApplyResult(true, $"Updating to v{check.LatestVersion}. {AppPaths.AppDisplayName} will restart momentarily...", true);
            }

            // Fallback: launch packaged Inno Setup installer silently
            string installerName = Path.GetFileName(new Uri(check.InstallerUrl!).LocalPath);
            string installerPath = Path.Combine(AppPaths.UpdateDir, installerName);
            progress?.Report($"Downloading installer {installerName}...");
            using (var resp = await Http.GetAsync(check.InstallerUrl!, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var dst = File.Create(installerPath);
                await src.CopyToAsync(dst, ct).ConfigureAwait(false);
            }

            if (!string.IsNullOrWhiteSpace(check.ChecksumUrl))
            {
                var expectedContent = await Http.GetStringAsync(check.ChecksumUrl, ct).ConfigureAwait(false);
                if (!VerifyChecksumManifest(expectedContent, installerName, ComputeSha256Hex(installerPath)))
                {
                    File.Delete(installerPath);
                    return new UpdateApplyResult(false, "Installer SHA-256 verification failed! Aborted safely.", false);
                }
            }

            Process.Start(new ProcessStartInfo(installerPath, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS")
            {
                UseShellExecute = true
            });
            return new UpdateApplyResult(true, $"Running silent installer for v{check.LatestVersion}...", true);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Update staging failed", ex);
            return new UpdateApplyResult(false, $"Update failed safely (no changes applied): {ex.Message}", false);
        }
    }

    public static string ComputeSha256Hex(string filePath)
    {
        using var fs = File.OpenRead(filePath);
        var hash = SHA256.HashData(fs);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static bool VerifyChecksumManifest(string manifestText, string fileName, string actualHexLower)
    {
        var lines = manifestText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var rawLine in lines)
        {
            var parts = rawLine.Trim().Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                var hash = parts[0].Trim().ToLowerInvariant();
                var name = parts[^1].Trim().TrimStart('*');
                if (name.Equals(fileName, StringComparison.OrdinalIgnoreCase) || lines.Length == 1)
                {
                    return string.Equals(hash, actualHexLower, StringComparison.OrdinalIgnoreCase);
                }
            }
            else if (parts.Length == 1 && parts[0].Length == 64 && lines.Length == 1)
            {
                return string.Equals(parts[0], actualHexLower, StringComparison.OrdinalIgnoreCase);
            }
        }
        return false;
    }

    public static async Task<bool> RunHealthcheckAsync(string exePath, CancellationToken ct = default)
    {
        try
        {
            var psi = new ProcessStartInfo(exePath, "--healthcheck")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc is null) return false;
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            return proc.ExitCode == 0;
        }
        catch { return false; }
    }

    public static void WriteAtomicSwapWithRollbackScript(
        string scriptPath,
        int currentPid,
        string stagedDir,
        string installDir,
        string backupDir,
        bool relaunchAfterSwap = true)
    {
        string relaunchFlag = relaunchAfterSwap ? "$true" : "$false";
        string ps = $$"""
            $ErrorActionPreference = 'Stop'
            $targetPid = {{currentPid}}
            $stagedDir = '{{stagedDir.Replace("'", "''")}}'
            $installDir = '{{installDir.Replace("'", "''")}}'
            $backupDir = '{{backupDir.Replace("'", "''")}}'
            $relaunch = {{relaunchFlag}}
            $logDir = Join-Path $env:LOCALAPPDATA 'TatchiPenRingu\logs'
            New-Item -ItemType Directory -Path $logDir -Force | Out-Null
            $logPath = Join-Path $logDir 'updater.log'

            function Log($msg) {
                Add-Content -Path $logPath -Value "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') $msg"
            }

            try {
                if ($targetPid -gt 0) {
                    Log "Waiting for PID $targetPid to exit..."
                    $deadline = (Get-Date).AddSeconds(12)
                    while ((Get-Process -Id $targetPid -ErrorAction SilentlyContinue) -and ((Get-Date) -lt $deadline)) {
                        Start-Sleep -Milliseconds 200
                    }
                    if (Get-Process -Id $targetPid -ErrorAction SilentlyContinue) {
                        Stop-Process -Id $targetPid -Force -ErrorAction SilentlyContinue
                        Start-Sleep -Milliseconds 300
                    }
                }

                New-Item -ItemType Directory -Path $backupDir -Force | Out-Null
                New-Item -ItemType Directory -Path $installDir -Force | Out-Null

                Log "Backing up current installation to $backupDir..."
                Copy-Item -Path (Join-Path $installDir '*') -Destination $backupDir -Recurse -Force -ErrorAction SilentlyContinue

                Log "Applying staged files to $installDir..."
                Copy-Item -Path (Join-Path $stagedDir '*') -Destination $installDir -Recurse -Force

                $exe = Join-Path $installDir 'TatchiPenRingu.exe'
                Log "Running post-swap healthcheck..."
                $hc = Start-Process -FilePath $exe -ArgumentList '--healthcheck' -Wait -PassThru -WindowStyle Hidden
                if ($hc.ExitCode -ne 0) {
                    throw "Post-swap healthcheck failed with exit code $($hc.ExitCode)"
                }

                Log "Healthcheck passed!"
                if ($relaunch) {
                    Start-Process -FilePath $exe -ArgumentList '--minimized'
                }
            }
            catch {
                Log "ERROR during update: $($_.Exception.Message). Rolling back from $backupDir..."
                try {
                    Copy-Item -Path (Join-Path $backupDir '*') -Destination $installDir -Recurse -Force
                    $exe = Join-Path $installDir 'TatchiPenRingu.exe'
                    if ($relaunch -and (Test-Path $exe)) {
                        Start-Process -FilePath $exe -ArgumentList '--minimized'
                    }
                    Log "Rollback succeeded."
                } catch {
                    Log "CRITICAL rollback error: $($_.Exception.Message)"
                }
            }
            """;

        File.WriteAllText(scriptPath, ps);
    }

    private static string? FindStagedExecutable(string stagingDir)
    {
        var direct = Path.Combine(stagingDir, "TatchiPenRingu.exe");
        if (File.Exists(direct)) return direct;
        return Directory.GetFiles(stagingDir, "TatchiPenRingu.exe", SearchOption.AllDirectories).FirstOrDefault();
    }
}
