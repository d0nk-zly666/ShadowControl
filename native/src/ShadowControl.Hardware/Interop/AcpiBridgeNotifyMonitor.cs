using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ShadowControl.Hardware.Interop;

/// <summary>
/// Persistent, strictly read-only EC / ACPI Q-Event monitor aligned with the vendor service
/// <c>DoEventWork</c> loop (RVA <c>0x5CD8</c>).
/// Opens an independent AcpiBridge handle, registers a manual-reset Win32 wait event once via
/// IOCTL <c>0x00322404</c>, waits on <c>[notifyEvent, stopEvent]</c>, and reads the 64-bit notify value
/// via IOCTL <c>0x00322408</c> (raising the low 32 bits through <see cref="NotifyReceived"/>).
/// Never writes <c>AppSettings</c> page 1 offset <c>0x0C</c> or any EC/BIOS state.
/// </summary>
public sealed class AcpiBridgeNotifyMonitor : IDisposable
{
    private const uint WaitObject0 = 0x0000_0000;
    private const uint WaitObject1 = 0x0000_0001;
    private const uint Infinite = 0xFFFF_FFFF;

    private readonly object _sync = new();
    private SafeFileHandle? _deviceHandle;
    private SafeWaitHandle? _notifyEvent;
    private SafeWaitHandle? _stopEvent;
    private Thread? _workerThread;
    private long _generation;
    private volatile bool _running;
    private volatile bool _stopRequested;
    private bool _disposed;

    /// <summary>
    /// Raised on the monitor background thread when an EC/ACPI Q-Event notification arrives.
    /// Subscribers should avoid blocking and marshal UI updates as needed.
    /// </summary>
    public event Action<uint>? NotifyReceived;

    /// <summary>
    /// Raised if the monitor background loop exits unexpectedly due to a driver read error.
    /// </summary>
    public event Action<string>? MonitorFaulted;

    /// <summary>Gets whether the background listener loop is currently active.</summary>
    public bool IsRunning => _running;

    /// <summary>Gets the most recent start or runtime diagnostic error, if any.</summary>
    public string? LastError { get; private set; }

    /// <summary>
    /// Opens an AcpiBridge handle, registers the notify event via IOCTL <c>0x00322404</c>,
    /// and starts the background wait thread. Returns <c>false</c> with a diagnostic <paramref name="error"/>
    /// if the device cannot be opened or the wait-event slot is occupied/unavailable.
    /// </summary>
    public bool TryStart(out string? error)
    {
        Thread? oldWorkerToWait = null;

        lock (_sync)
        {
            if (_disposed)
            {
                error = "AcpiBridgeNotifyMonitor has been disposed.";
                LastError = error;
                return false;
            }

            if (_running && _workerThread is { IsAlive: true })
            {
                error = null;
                return true;
            }

            if (_workerThread is { IsAlive: true })
            {
                if (Thread.CurrentThread == _workerThread)
                {
                    error = "AcpiBridgeNotifyMonitor is stopping on the current thread; retry TryStart after Stop completes.";
                    LastError = error;
                    return false;
                }

                oldWorkerToWait = _workerThread;
            }
        }

        if (oldWorkerToWait != null)
        {
            _ = oldWorkerToWait.Join(TimeSpan.FromSeconds(2));
        }

        lock (_sync)
        {
            if (_disposed)
            {
                error = "AcpiBridgeNotifyMonitor has been disposed.";
                LastError = error;
                return false;
            }

            if (_running && _workerThread is { IsAlive: true })
            {
                error = null;
                return true;
            }

            if (_workerThread is { IsAlive: true })
            {
                error = "Previous AcpiBridgeNotifyMonitor worker thread is still shutting down.";
                LastError = error;
                return false;
            }

            CleanupHandlesLocked();
            _workerThread = null;

            SafeFileHandle? deviceHandle = null;
            SafeWaitHandle? notifyEvent = null;
            SafeWaitHandle? stopEvent = null;

            try
            {
                IReadOnlyList<string> paths = AcpiBridgeNative.EnumerateDevicePaths();
                if (paths.Count == 0)
                {
                    error = "AcpiBridge device interface ({86994c74-ad43-4812-b7e7-0c420b5c5fd7}) was not found.";
                    LastError = error;
                    return false;
                }

                deviceHandle = AcpiBridgeNative.CreateFileW(
                    paths[0],
                    AcpiBridgeNative.GenericRead | AcpiBridgeNative.GenericWrite,
                    AcpiBridgeNative.FileShareRead | AcpiBridgeNative.FileShareWrite,
                    nint.Zero,
                    AcpiBridgeNative.OpenExisting,
                    0,
                    nint.Zero);

                if (deviceHandle.IsInvalid)
                {
                    int win32 = Marshal.GetLastWin32Error();
                    error = $"CreateFileW('{paths[0]}') failed (Win32 error {win32}: {new Win32Exception(win32).Message}).";
                    LastError = error;
                    return false;
                }

                notifyEvent = AcpiBridgeNative.CreateEventW(nint.Zero, bManualReset: true, bInitialState: false, null);
                if (notifyEvent.IsInvalid)
                {
                    int win32 = Marshal.GetLastWin32Error();
                    error = $"CreateEventW(notify) failed (Win32 error {win32}: {new Win32Exception(win32).Message}).";
                    LastError = error;
                    return false;
                }

                stopEvent = AcpiBridgeNative.CreateEventW(nint.Zero, bManualReset: true, bInitialState: false, null);
                if (stopEvent.IsInvalid)
                {
                    int win32 = Marshal.GetLastWin32Error();
                    error = $"CreateEventW(stop) failed (Win32 error {win32}: {new Win32Exception(win32).Message}).";
                    LastError = error;
                    return false;
                }

                // Register wait event ONCE: 8-byte ACPI_HSA_WAIT_EVENT { IntPtr HsaEvent }.
                byte[] regBuf = new byte[8];
                BinaryPrimitives.WriteInt64LittleEndian(regBuf, notifyEvent.DangerousGetHandle().ToInt64());

                bool registered = AcpiBridgeNative.DeviceIoControl(
                    deviceHandle,
                    AcpiBridgeNative.IoctlRegisterWaitEvent,
                    regBuf,
                    regBuf.Length,
                    null!,
                    0,
                    out _,
                    nint.Zero);

                if (!registered)
                {
                    int win32 = Marshal.GetLastWin32Error();
                    error = $"IOCTL 0x00322404 (register wait event) failed (Win32 error {win32}: {new Win32Exception(win32).Message}).";
                    LastError = error;
                    return false;
                }

                long generation = ++_generation;
                SafeFileHandle activeDevice = deviceHandle;
                SafeWaitHandle activeNotify = notifyEvent;
                SafeWaitHandle activeStop = stopEvent;

                _deviceHandle = deviceHandle;
                _notifyEvent = notifyEvent;
                _stopEvent = stopEvent;
                deviceHandle = null;
                notifyEvent = null;
                stopEvent = null;

                _stopRequested = false;
                _running = true;
                LastError = null;

                _workerThread = new Thread(() => WaitLoop(generation, activeDevice, activeNotify, activeStop))
                {
                    IsBackground = true,
                    Name = nameof(AcpiBridgeNotifyMonitor),
                };
                _workerThread.Start();

                error = null;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                LastError = error;
                return false;
            }
            finally
            {
                stopEvent?.Dispose();
                notifyEvent?.Dispose();
                deviceHandle?.Dispose();
            }
        }
    }

    /// <summary>
    /// Signals the monitor loop to stop, waits for the background thread to exit (unless invoked from
    /// within the monitor thread itself), and releases all native handles.
    /// </summary>
    public void Stop()
    {
        Thread? workerToJoin = null;

        lock (_sync)
        {
            if (_workerThread == null && _deviceHandle == null && _notifyEvent == null && _stopEvent == null)
            {
                _running = false;
                return;
            }

            _stopRequested = true;
            _running = false;

            if (_stopEvent is { IsInvalid: false, IsClosed: false })
            {
                _ = SetEvent(_stopEvent);
            }

            if (_workerThread != null)
            {
                if (Thread.CurrentThread == _workerThread)
                {
                    return;
                }

                workerToJoin = _workerThread;
            }
        }

        if (workerToJoin is { IsAlive: true })
        {
            workerToJoin.Join();
        }

        lock (_sync)
        {
            if (_workerThread == workerToJoin)
            {
                CleanupHandlesLocked();
                _workerThread = null;
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        Stop();
    }

    private void WaitLoop(
        long generation,
        SafeFileHandle deviceHandle,
        SafeWaitHandle notifyEvent,
        SafeWaitHandle stopEvent)
    {

        byte[] notifyBuf = new byte[8];
        string? faultError = null;
        bool notifyRefAdded = false;
        bool stopRefAdded = false;

        try
        {
            notifyEvent.DangerousAddRef(ref notifyRefAdded);
            stopEvent.DangerousAddRef(ref stopRefAdded);
            nint[] waitHandles = [notifyEvent.DangerousGetHandle(), stopEvent.DangerousGetHandle()];

            while (!_stopRequested)
            {
                uint waitResult = WaitForMultipleObjects((uint)waitHandles.Length, waitHandles, bWaitAll: false, Infinite);
                if (_stopRequested || waitResult == WaitObject1 || waitResult != WaitObject0)
                {
                    if (!_stopRequested && waitResult != WaitObject0 && waitResult != WaitObject1)
                    {
                        int win32 = Marshal.GetLastWin32Error();
                        faultError = $"WaitForMultipleObjects returned 0x{waitResult:X8} (Win32 error {win32}).";
                    }

                    break;
                }

                _ = AcpiBridgeNative.ResetEvent(notifyEvent);

                Array.Clear(notifyBuf, 0, notifyBuf.Length);
                bool ok = AcpiBridgeNative.DeviceIoControl(
                    deviceHandle,
                    AcpiBridgeNative.IoctlReadNotifyValue,
                    null!,
                    0,
                    notifyBuf,
                    notifyBuf.Length,
                    out uint bytesReturned,
                    nint.Zero);

                if (!ok)
                {
                    if (_stopRequested)
                    {
                        break;
                    }

                    int win32 = Marshal.GetLastWin32Error();
                    faultError = $"IOCTL 0x00322408 (read notify value) failed (Win32 error {win32}: {new Win32Exception(win32).Message}).";
                    break;
                }

                if (bytesReturned >= 4)
                {
                    ulong rawNotify = BinaryPrimitives.ReadUInt64LittleEndian(notifyBuf);
                    uint code = unchecked((uint)(rawNotify & 0xFFFF_FFFF));
                    try
                    {
                        NotifyReceived?.Invoke(code);
                    }
                    catch
                    {
                        // Never let subscriber callback exceptions crash the monitor thread.
                    }
                }
            }
        }
        finally
        {
            if (stopRefAdded)
            {
                stopEvent.DangerousRelease();
            }

            if (notifyRefAdded)
            {
                notifyEvent.DangerousRelease();
            }

            lock (_sync)
            {
                if (_generation == generation)
                {
                    _running = false;
                    if (faultError != null)
                    {
                        LastError = faultError;
                    }

                    CleanupHandlesLocked();
                    _workerThread = null;
                }
                else
                {
                    notifyEvent.Dispose();
                    stopEvent.Dispose();
                    deviceHandle.Dispose();
                }
            }

            if (faultError != null)
            {
                try
                {
                    MonitorFaulted?.Invoke(faultError);
                }
                catch
                {
                }
            }
        }
    }

    private void CleanupHandlesLocked()
    {
        if (_notifyEvent != null)
        {
            _notifyEvent.Dispose();
            _notifyEvent = null;
        }

        if (_stopEvent != null)
        {
            _stopEvent.Dispose();
            _stopEvent = null;
        }

        if (_deviceHandle != null)
        {
            _deviceHandle.Dispose();
            _deviceHandle = null;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetEvent(SafeWaitHandle hEvent);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForMultipleObjects(
        uint nCount,
        [In] nint[] lpHandles,
        [MarshalAs(UnmanagedType.Bool)] bool bWaitAll,
        uint dwMilliseconds);
}
