using System.Diagnostics;
using TatchiPenRingu.Core;
using TatchiPenRingu.Input;

namespace TatchiPenRingu.Services;

public sealed class ScrollZoomLockService : IDisposable
{
    private const string DisableTaskName = "TatchiPenRinguTouchDisable";
    private const string EnableTaskName = "TatchiPenRinguTouchEnable";

    private readonly AppSettings _settings;
    private readonly InputHookService _inputHook;
    private bool _isLocked;
    private bool _hardwareTouchCurrentlyDisabled;
    private bool _hardwareTasksInstalled;
    private string? _detectedTouchInstanceId;

    public bool IsLocked => _isLocked;
    public bool IsHardwareTouchTaskReady => _hardwareTasksInstalled;
    public string? DetectedTouchScreenId => _detectedTouchInstanceId;

    public event Action<bool>? LockStateChanged;

    public ScrollZoomLockService(AppSettings settings, InputHookService inputHook)
    {
        _settings = settings;
        _inputHook = inputHook;
    }

    public async Task InitializeAsync()
    {
        _detectedTouchInstanceId = _settings.TouchScreenInstanceId ?? await DetectTouchScreenInstanceIdAsync().ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(_detectedTouchInstanceId) && _settings.TouchScreenInstanceId != _detectedTouchInstanceId)
        {
            _settings.TouchScreenInstanceId = _detectedTouchInstanceId;
            _settings.Save();
        }

        _hardwareTasksInstalled = await CheckHardwareTasksInstalledAsync().ConfigureAwait(false);

        if (_settings.TouchLockWasActive)
        {
            AppLogger.Warn("Startup crash recovery: TouchLockWasActive was true -> force re-enabling touchscreen.");
            if (_hardwareTasksInstalled)
            {
                await RunScheduledTaskAsync(EnableTaskName).ConfigureAwait(false);
            }
            _settings.TouchLockWasActive = false;
            _settings.Save();
        }

        AppLogger.Info($"ScrollZoomLockService ready (touchId={_detectedTouchInstanceId ?? "none"}, hwTaskReady={_hardwareTasksInstalled})");
    }

    public async Task<bool> ToggleAsync()
    {
        await SetLockedAsync(!_isLocked, "user_toggle").ConfigureAwait(false);
        return _isLocked;
    }

    public async Task SetLockedAsync(bool locked, string reason)
    {
        if (_isLocked == locked && (!locked || !_hardwareTasksInstalled || _hardwareTouchCurrentlyDisabled))
            return;

        _isLocked = locked;
        _inputHook.IsScrollZoomLocked = locked;

        if (_hardwareTasksInstalled)
        {
            if (locked)
            {
                _settings.TouchLockWasActive = true;
                _settings.Save();
                if (await RunScheduledTaskAsync(DisableTaskName).ConfigureAwait(false))
                {
                    _hardwareTouchCurrentlyDisabled = true;
                }
            }
            else
            {
                await EnsureHardwareTouchEnabledAsync(reason).ConfigureAwait(false);
            }
        }

        AppLogger.Info($"Scroll/Zoom Lock set to {locked} (reason={reason}, hwTouchMuted={_hardwareTouchCurrentlyDisabled})");
        LockStateChanged?.Invoke(_isLocked);
    }

    public async Task OnForegroundChangedAsync(bool isXournalActive)
    {
        if (!_isLocked) return;

        if (!isXournalActive && _hardwareTouchCurrentlyDisabled)
        {
            await EnsureHardwareTouchEnabledAsync("left_xournal").ConfigureAwait(false);
        }
        else if (isXournalActive && _hardwareTasksInstalled && !_hardwareTouchCurrentlyDisabled)
        {
            _settings.TouchLockWasActive = true;
            _settings.Save();
            if (await RunScheduledTaskAsync(DisableTaskName).ConfigureAwait(false))
            {
                _hardwareTouchCurrentlyDisabled = true;
            }
        }
    }

    public void EmergencyUnlockSync(string reason)
    {
        _isLocked = false;
        _inputHook.IsScrollZoomLocked = false;
        if (_hardwareTouchCurrentlyDisabled || _settings.TouchLockWasActive)
        {
            try
            {
                if (_hardwareTasksInstalled) RunScheduledTaskSync(EnableTaskName);
            }
            catch { }
            _hardwareTouchCurrentlyDisabled = false;
            _settings.TouchLockWasActive = false;
            _settings.Save();
        }
        AppLogger.Info($"Scroll/Zoom emergency unlock ({reason})");
        LockStateChanged?.Invoke(false);
    }

    public async Task<(bool Success, string Message)> InstallHardwareTouchTasksWithUacAsync()
    {
        var touchId = _detectedTouchInstanceId ?? await DetectTouchScreenInstanceIdAsync().ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(touchId))
            return (false, "No separate HID touchscreen device was detected.");

        if (touchId.Contains("COL04", StringComparison.OrdinalIgnoreCase))
            return (false, "Safety guard aborted setup because device ID matched stylus collection.");

        try
        {
            var escapedId = touchId.Replace("\"", "");
            string cmd =
                $"schtasks /Create /TN \"{DisableTaskName}\" /TR \"pnputil.exe /disable-device \\\"{escapedId}\\\"\" /SC ONCE /ST 00:00 /RL HIGHEST /RU SYSTEM /F && " +
                $"schtasks /Create /TN \"{EnableTaskName}\" /TR \"pnputil.exe /enable-device \\\"{escapedId}\\\"\" /SC ONCE /ST 00:00 /RL HIGHEST /RU SYSTEM /F";

            var psi = new ProcessStartInfo("cmd.exe", $"/c {cmd}")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };

            using var proc = Process.Start(psi);
            if (proc is null) return (false, "UAC setup was cancelled.");
            await proc.WaitForExitAsync().ConfigureAwait(false);

            _hardwareTasksInstalled = await CheckHardwareTasksInstalledAsync().ConfigureAwait(false);
            return _hardwareTasksInstalled
                ? (true, $"Full touchscreen palm-lock enabled for {touchId} (stylus stays 100% active).")
                : (false, "Scheduled tasks were not created (UAC declined or denied).");
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Hardware touch task UAC setup cancelled or failed: {ex.Message}");
            return (false, $"Setup cancelled or failed: {ex.Message}");
        }
    }

    private async Task EnsureHardwareTouchEnabledAsync(string reason)
    {
        if (_hardwareTasksInstalled)
        {
            await RunScheduledTaskAsync(EnableTaskName).ConfigureAwait(false);
        }
        _hardwareTouchCurrentlyDisabled = false;
        if (_settings.TouchLockWasActive)
        {
            _settings.TouchLockWasActive = false;
            _settings.Save();
        }
        AppLogger.Info($"Hardware touchscreen re-enabled ({reason})");
    }

    private static async Task<string?> DetectTouchScreenInstanceIdAsync()
    {
        try
        {
            var psi = new ProcessStartInfo("powershell.exe",
                "-NoProfile -NonInteractive -Command \"(Get-PnpDevice -Class HIDClass -Status OK | Where-Object { $_.FriendlyName -eq 'HID-compliant touch screen' } | Select-Object -First 1 -ExpandProperty InstanceId)\"")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc is null) return null;
            var output = (await proc.StandardOutput.ReadToEndAsync().ConfigureAwait(false)).Trim();
            await proc.WaitForExitAsync().ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(output) ? null : output;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<bool> CheckHardwareTasksInstalledAsync()
        => await QueryTaskExistsAsync(DisableTaskName).ConfigureAwait(false)
           && await QueryTaskExistsAsync(EnableTaskName).ConfigureAwait(false);

    private static async Task<bool> QueryTaskExistsAsync(string taskName)
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", $"/Query /TN \"{taskName}\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc is null) return false;
            await proc.WaitForExitAsync().ConfigureAwait(false);
            return proc.ExitCode == 0;
        }
        catch { return false; }
    }

    private static async Task<bool> RunScheduledTaskAsync(string taskName)
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", $"/Run /TN \"{taskName}\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc is null) return false;
            await proc.WaitForExitAsync().ConfigureAwait(false);
            return proc.ExitCode == 0;
        }
        catch { return false; }
    }

    private static void RunScheduledTaskSync(string taskName)
    {
        var psi = new ProcessStartInfo("schtasks.exe", $"/Run /TN \"{taskName}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi);
        proc?.WaitForExit(3000);
    }

    public void Dispose() => EmergencyUnlockSync("app_exit");
}
