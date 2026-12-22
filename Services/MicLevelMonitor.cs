using System.Runtime.InteropServices;

namespace GeminiDesk.Services;

/// <summary>
/// Lightweight, read-only Windows Core Audio (WASAPI) peak meter for the default microphone.
/// Does NOT open a capture stream, so it never conflicts with WebView2/Chromium dictation.
/// </summary>
public sealed class MicLevelMonitor : IDisposable
{
    private const int CLSCTX_ALL = 0x17;
    private const int EDataFlowCapture = 1;
    private const int ERoleConsole = 0;

    private IMMDeviceEnumerator? _enumerator;
    private IMMDevice? _device;
    private IAudioMeterInformation? _meter;
    private bool _initAttempted;
    private bool _disposed;

    public float GetPeakLevel()
    {
        if (_disposed) return 0f;

        if (!_initAttempted)
        {
            TryInitialize();
        }

        if (_meter is null) return 0f;

        try
        {
            int hr = _meter.GetPeakValue(out float peak);
            if (hr == 0 && !float.IsNaN(peak) && !float.IsInfinity(peak))
            {
                return Math.Clamp(peak, 0f, 1f);
            }
        }
        catch
        {
            // Device may have changed or disconnected; allow re-init next session.
            ResetComObjects();
            _initAttempted = false;
        }

        return 0f;
    }

    public void Reset()
    {
        ResetComObjects();
        _initAttempted = false;
    }

    private void TryInitialize()
    {
        _initAttempted = true;
        try
        {
            var enumeratorType = Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"));
            if (enumeratorType is null) return;

            _enumerator = Activator.CreateInstance(enumeratorType) as IMMDeviceEnumerator;
            if (_enumerator is null) return;

            int hr = _enumerator.GetDefaultAudioEndpoint(EDataFlowCapture, ERoleConsole, out _device);
            if (hr != 0 || _device is null) return;

            Guid meterIid = typeof(IAudioMeterInformation).GUID;
            hr = _device.Activate(ref meterIid, CLSCTX_ALL, IntPtr.Zero, out object meterObj);
            if (hr == 0)
            {
                _meter = meterObj as IAudioMeterInformation;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"MicLevelMonitor init skipped: {ex.Message}");
            ResetComObjects();
        }
    }

    private void ResetComObjects()
    {
        if (_meter is not null)
        {
            try { Marshal.ReleaseComObject(_meter); } catch { }
            _meter = null;
        }
        if (_device is not null)
        {
            try { Marshal.ReleaseComObject(_device); } catch { }
            _device = null;
        }
        if (_enumerator is not null)
        {
            try { Marshal.ReleaseComObject(_enumerator); } catch { }
            _enumerator = null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ResetComObjects();
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [ComImport]
    [Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeterInformation
    {
        int GetPeakValue(out float pfPeak);
    }
}
