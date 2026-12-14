using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DeskWeave.Services;

internal sealed class WifiConnectionMonitor : IDisposable
{
    private const uint AcmSource = 0x00000008;
    private const uint ConnectionComplete = 10;

    private readonly NotificationCallback _callback;
    private IntPtr _handle;
    private long _version;

    internal WifiConnectionMonitor()
    {
        _callback = OnNotification;
        var result = WlanOpenHandle(2, IntPtr.Zero, out _, out _handle);
        if (result != 0)
        {
            Trace.TraceWarning("Wi-Fi connection notifications unavailable: {0}", result);
            return;
        }

        result = WlanRegisterNotification(_handle, AcmSource, false, _callback, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (result != 0)
        {
            Trace.TraceWarning("Wi-Fi connection notifications unavailable: {0}", result);
            WlanCloseHandle(_handle, IntPtr.Zero);
            _handle = IntPtr.Zero;
        }
    }

    internal long Version => Interlocked.Read(ref _version);

    private void OnNotification(ref NotificationData data, IntPtr context)
    {
        if (data.Source == AcmSource && data.Code == ConnectionComplete)
        {
            Interlocked.Increment(ref _version);
        }
    }

    public void Dispose()
    {
        if (_handle != IntPtr.Zero)
        {
            var result = WlanCloseHandle(_handle, IntPtr.Zero);
            if (result != 0) Trace.TraceWarning("Closing Wi-Fi notifications failed: {0}", result);
            _handle = IntPtr.Zero;
        }

        GC.KeepAlive(_callback);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NotificationData
    {
        internal uint Source;
        internal uint Code;
        internal Guid InterfaceId;
        internal uint DataSize;
        internal IntPtr Data;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void NotificationCallback(ref NotificationData data, IntPtr context);

    [DllImport("wlanapi.dll")]
    private static extern uint WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiatedVersion, out IntPtr handle);

    [DllImport("wlanapi.dll")]
    private static extern uint WlanRegisterNotification(IntPtr handle, uint source, [MarshalAs(UnmanagedType.Bool)] bool ignoreDuplicates,
        NotificationCallback callback, IntPtr context, IntPtr reserved, IntPtr previousSource);

    [DllImport("wlanapi.dll")]
    private static extern uint WlanCloseHandle(IntPtr handle, IntPtr reserved);
}
