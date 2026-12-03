using System.Runtime.InteropServices;

namespace DeskMate.Platform.Windows.Services;

/// <summary>
/// Reads instantaneous master output peak volume [0..1] via Windows Core Audio (<c>IAudioMeterInformation</c>)
/// without recording, capturing, or processing any audio samples.
/// </summary>
public sealed class WindowsAudioMeter : IDisposable
{
    private const int EDataFlowRender = 0;
    private const int ERoleMultimedia = 1;
    private const int ERoleConsole = 0;
    private const uint ClsCtxAll = 23; // CLSCTX_INPROC_SERVER | CLSCTX_INPROC_HANDLER | CLSCTX_LOCAL_SERVER | CLSCTX_REMOTE_SERVER

    private static readonly Guid ClsidMmDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidAudioMeterInformation = new("C02216F6-8C67-4B5B-9D00-D008E73E0064");

    private IMMDeviceEnumerator? _enumerator;
    private IMMDevice? _device;
    private IAudioMeterInformation? _meter;
    private string? _deviceId;
    private long _lastEndpointCheckTick;
    private long _nextRetryTick;
    private bool _disposed;

    /// <summary>
    /// Reads the current output peak level in [0.0, 1.0]. Returns 0.0 safely when muted, silent, or no audio endpoint exists.
    /// </summary>
    public double ReadPeakLevel()
    {
        if (_disposed)
        {
            return 0.0;
        }

        long nowTick = Environment.TickCount64;

        try
        {
            if (_meter is null)
            {
                if (nowTick < _nextRetryTick)
                {
                    return 0.0;
                }

                if (!TryBindDefaultEndpoint(nowTick))
                {
                    _nextRetryTick = nowTick + 2500;
                    return 0.0;
                }
            }
            else if (nowTick - _lastEndpointCheckTick >= 5000)
            {
                _lastEndpointCheckTick = nowTick;
                RefreshIfDefaultChanged(nowTick);
            }

            if (_meter is null)
            {
                return 0.0;
            }

            int hr = _meter.GetPeakValue(out float peak);
            if (hr != 0)
            {
                ReleaseEndpointOnly();
                _nextRetryTick = nowTick + 1000;
                return 0.0;
            }

            return float.IsFinite(peak) ? Math.Clamp((double)peak, 0.0, 1.0) : 0.0;
        }
        catch
        {
            ReleaseEndpointOnly();
            _nextRetryTick = nowTick + 2500;
            return 0.0;
        }
    }

    private bool TryBindDefaultEndpoint(long nowTick)
    {
        if (_enumerator is null)
        {
            Type? enumType = Type.GetTypeFromCLSID(ClsidMmDeviceEnumerator, throwOnError: false);
            if (enumType is null)
            {
                return false;
            }

            _enumerator = Activator.CreateInstance(enumType) as IMMDeviceEnumerator;
            if (_enumerator is null)
            {
                return false;
            }
        }

        IMMDevice? device = QueryDefaultRenderDevice(_enumerator);
        if (device is null)
        {
            return false;
        }

        if (!TryActivateMeter(device, out IAudioMeterInformation? meter))
        {
            ReleaseCom(ref device);
            return false;
        }

        _ = device.GetId(out string? devId);
        ReleaseEndpointOnly();
        _device = device;
        _meter = meter;
        _deviceId = devId;
        _lastEndpointCheckTick = nowTick;
        return true;
    }

    private void RefreshIfDefaultChanged(long nowTick)
    {
        if (_enumerator is null)
        {
            return;
        }

        IMMDevice? current = QueryDefaultRenderDevice(_enumerator);
        if (current is null)
        {
            ReleaseEndpointOnly();
            return;
        }

        _ = current.GetId(out string? currentId);
        if (string.Equals(currentId, _deviceId, StringComparison.OrdinalIgnoreCase))
        {
            ReleaseCom(ref current);
            return;
        }

        if (TryActivateMeter(current, out IAudioMeterInformation? meter))
        {
            ReleaseEndpointOnly();
            _device = current;
            _meter = meter;
            _deviceId = currentId;
            _lastEndpointCheckTick = nowTick;
        }
        else
        {
            ReleaseCom(ref current);
        }
    }

    private static IMMDevice? QueryDefaultRenderDevice(IMMDeviceEnumerator enumerator)
    {
        int hr = enumerator.GetDefaultAudioEndpoint(EDataFlowRender, ERoleMultimedia, out IMMDevice? device);
        if (hr == 0 && device is not null)
        {
            return device;
        }

        hr = enumerator.GetDefaultAudioEndpoint(EDataFlowRender, ERoleConsole, out device);
        return hr == 0 ? device : null;
    }

    private static bool TryActivateMeter(IMMDevice device, out IAudioMeterInformation? meter)
    {
        Guid iid = IidAudioMeterInformation;
        int hr = device.Activate(ref iid, ClsCtxAll, nint.Zero, out object? raw);
        if (hr == 0 && raw is IAudioMeterInformation typed)
        {
            meter = typed;
            return true;
        }

        if (raw is not null && Marshal.IsComObject(raw))
        {
            Marshal.ReleaseComObject(raw);
        }

        meter = null;
        return false;
    }

    private void ReleaseEndpointOnly()
    {
        ReleaseCom(ref _meter);
        ReleaseCom(ref _device);
        _deviceId = null;
    }

    private static void ReleaseCom<T>(ref T? comObj) where T : class
    {
        if (comObj is null)
        {
            return;
        }

        try
        {
            if (Marshal.IsComObject(comObj))
            {
                Marshal.ReleaseComObject(comObj);
            }
        }
        catch
        {
            // Ignore shutdown COM release races.
        }
        finally
        {
            comObj = null;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ReleaseEndpointOnly();
        ReleaseCom(ref _enumerator);
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(int dataFlow, uint dwStateMask, out nint ppDevices);

        [PreserveSig]
        int GetDefaultAudioEndpoint(int dataFlow, int role, [MarshalAs(UnmanagedType.Interface)] out IMMDevice? ppEndpoint);

        [PreserveSig]
        int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, [MarshalAs(UnmanagedType.Interface)] out IMMDevice? ppDevice);

        [PreserveSig]
        int RegisterEndpointNotificationCallback(nint pClient);

        [PreserveSig]
        int UnregisterEndpointNotificationCallback(nint pClient);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(
            ref Guid iid,
            uint dwClsCtx,
            nint pActivationParams,
            [MarshalAs(UnmanagedType.IUnknown)] out object? ppInterface);

        [PreserveSig]
        int OpenPropertyStore(uint stgmAccess, out nint ppProperties);

        [PreserveSig]
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string? ppstrId);

        [PreserveSig]
        int GetState(out uint pdwState);
    }

    [ComImport]
    [Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeterInformation
    {
        [PreserveSig]
        int GetPeakValue(out float pfPeak);

        [PreserveSig]
        int GetMeteringChannelCount(out uint pnChannelCount);

        [PreserveSig]
        int GetChannelsPeakValues(uint u32ChannelCount, nint afPeakValues);

        [PreserveSig]
        int QueryHardwareSupport(out uint pdwHardwareSupportMask);
    }
}
