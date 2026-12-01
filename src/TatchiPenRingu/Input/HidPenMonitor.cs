using System.Runtime.InteropServices;
using System.Windows.Interop;
using TatchiPenRingu.Core;
using TatchiPenRingu.Native;

namespace TatchiPenRingu.Input;

public sealed class HidPenMonitor : IDisposable
{
    private HwndSource? _hwndSource;
    private readonly Dictionary<IntPtr, IntPtr> _preparsedCache = new();
    private readonly ushort[] _usageBuffer = new ushort[32];
    private bool _disposed;

    public event Action<bool, bool, bool, long>? PenReportReceived;
    public bool IsRegistered { get; private set; }

    public void Start()
    {
        if (_hwndSource is not null) return;

        try
        {
            var parameters = new HwndSourceParameters("TatchiPenRinguHidPenSink")
            {
                Width = 0,
                Height = 0,
                WindowStyle = 0,
                ParentWindow = new IntPtr(-3) // HWND_MESSAGE
            };

            _hwndSource = new HwndSource(parameters);
            _hwndSource.AddHook(WndProc);

            Win32.RAWINPUTDEVICE[] devices =
            [
                new Win32.RAWINPUTDEVICE
                {
                    usUsagePage = Win32.HID_USAGE_PAGE_DIGITIZER,
                    usUsage = Win32.HID_USAGE_DIGITIZER_PEN,
                    dwFlags = Win32.RIDEV_INPUTSINK,
                    hwndTarget = _hwndSource.Handle
                }
            ];

            IsRegistered = Win32.RegisterRawInputDevices(devices, 1, (uint)Marshal.SizeOf<Win32.RAWINPUTDEVICE>());
            AppLogger.Info($"HidPenMonitor registered RawInput pen sink: {IsRegistered}");
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to start HidPenMonitor", ex);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32.WM_INPUT)
        {
            ProcessRawInput(lParam);
        }
        return IntPtr.Zero;
    }

    private void ProcessRawInput(IntPtr hRawInput)
    {
        try
        {
            uint headerSize = (uint)Marshal.SizeOf<Win32.RAWINPUTHEADER>();
            uint dataSize = 0;
            if (Win32.GetRawInputData(hRawInput, Win32.RID_INPUT, IntPtr.Zero, ref dataSize, headerSize) != 0 || dataSize == 0)
                return;

            IntPtr buffer = Marshal.AllocHGlobal((int)dataSize);
            try
            {
                if (Win32.GetRawInputData(hRawInput, Win32.RID_INPUT, buffer, ref dataSize, headerSize) != dataSize)
                    return;

                var header = Marshal.PtrToStructure<Win32.RAWINPUTHEADER>(buffer);
                if (header.dwType != Win32.RIM_TYPEHID)
                    return;

                IntPtr preparsed = GetOrCachePreparsedData(header.hDevice);
                if (preparsed == IntPtr.Zero)
                    return;

                IntPtr rawHidPtr = IntPtr.Add(buffer, (int)headerSize);
                var rawHid = Marshal.PtrToStructure<Win32.RAWHID>(rawHidPtr);
                if (rawHid.dwSizeHid == 0 || rawHid.dwCount == 0 || rawHid.dwSizeHid > 256)
                    return;

                IntPtr reportBase = IntPtr.Add(rawHidPtr, Marshal.SizeOf<Win32.RAWHID>());
                var report = new byte[rawHid.dwSizeHid];
                long nowMs = Environment.TickCount64;

                for (uint i = 0; i < rawHid.dwCount; i++)
                {
                    Marshal.Copy(IntPtr.Add(reportBase, (int)(i * rawHid.dwSizeHid)), report, 0, (int)rawHid.dwSizeHid);

                    uint usageLen = (uint)_usageBuffer.Length;
                    int status = Win32.HidP_GetUsages(
                        0,
                        Win32.HID_USAGE_PAGE_DIGITIZER,
                        0,
                        _usageBuffer,
                        ref usageLen,
                        preparsed,
                        report,
                        rawHid.dwSizeHid);

                    if (status < 0) continue;

                    bool inRange = false;
                    bool tipDown = false;
                    bool barrelDown = false;

                    for (uint u = 0; u < usageLen; u++)
                    {
                        switch (_usageBuffer[u])
                        {
                            case Win32.HID_USAGE_IN_RANGE: inRange = true; break;
                            case Win32.HID_USAGE_TIP_SWITCH: tipDown = true; break;
                            case Win32.HID_USAGE_BARREL_SWITCH: barrelDown = true; break;
                        }
                    }

                    PenReportReceived?.Invoke(inRange, tipDown, barrelDown, nowMs);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch { }
    }

    private IntPtr GetOrCachePreparsedData(IntPtr hDevice)
    {
        if (_preparsedCache.TryGetValue(hDevice, out var cached))
            return cached;

        uint size = 0;
        Win32.GetRawInputDeviceInfo(hDevice, Win32.RIDI_PREPARSEDDATA, IntPtr.Zero, ref size);
        if (size == 0 || size > 65536) return IntPtr.Zero;

        IntPtr ptr = Marshal.AllocHGlobal((int)size);
        if (Win32.GetRawInputDeviceInfo(hDevice, Win32.RIDI_PREPARSEDDATA, ptr, ref size) == unchecked((uint)-1))
        {
            Marshal.FreeHGlobal(ptr);
            return IntPtr.Zero;
        }

        _preparsedCache[hDevice] = ptr;
        return ptr;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (_hwndSource is not null)
            {
                _hwndSource.RemoveHook(WndProc);
                _hwndSource.Dispose();
                _hwndSource = null;
            }
        }
        catch { }

        foreach (var ptr in _preparsedCache.Values)
        {
            try { Marshal.FreeHGlobal(ptr); } catch { }
        }
        _preparsedCache.Clear();
    }
}
