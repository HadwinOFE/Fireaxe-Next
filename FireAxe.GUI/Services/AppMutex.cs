using Microsoft.Win32.SafeHandles;
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;

namespace FireAxe;

internal sealed class AppMutex(string name = "cecf873b6deb4f2790bbddd75964bbca") : IDisposable
{
    public void Dispose() => Release();
    private WaitHandle? _mutex;
    private KernelHandle? _activate;
    private RegisteredWaitHandle? _listener;

    // Acquire and release on the main thread. A restart waits for shutdown or
    // cancellation, whereas a normal second launch only signals the owner.
    public bool TryEnter(string? restartId)
    {
        if (_mutex != null) throw new InvalidOperationException("Already acquired.");
        WaitHandle? mutex = null;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // Create the event first so a launch during initialization is
                // remembered even before the owner starts its UI listener.
                _activate = CreateObject(name + "_Wake", isEvent: true);
                mutex = CreateObject(name, isEvent: false);
            }
            else
            {
                mutex = new Mutex(false, name);
            }

            using var cancel = OperatingSystem.IsWindows() && restartId != null &&
                EventWaitHandle.TryOpenExisting(restartId, out var handle) ? handle : null;
            bool entered;
            try
            {
                entered = cancel == null
                    ? mutex.WaitOne(0)
                    : WaitHandle.WaitAny([cancel, mutex]) == 1;
            }
            catch (AbandonedMutexException)
            {
                entered = true;
            }
            if (!entered)
            {
                if (restartId == null) SignalOwner();
                return false;
            }
            _mutex = mutex;
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            SignalOwner();
            return false;
        }
        finally
        {
            if (_mutex == null)
            {
                mutex?.Dispose();
                _activate?.Dispose();
                _activate = null;
            }
        }
    }

    private void SignalOwner()
    {
        if (_activate != null) SetEvent(_activate.SafeWaitHandle);
    }

    public void Listen(Action activate)
    {
        if (_activate != null)
            _listener = ThreadPool.RegisterWaitForSingleObject(_activate, (_, _) => activate(),
                null, Timeout.Infinite, executeOnlyOnce: false);
    }

    public void Release()
    {
        _listener?.Unregister(null);
        _listener = null;
        _activate?.Dispose();
        _activate = null;
        if (_mutex is Mutex mutex) mutex.ReleaseMutex();
        else if (_mutex != null) ReleaseMutex(_mutex.SafeWaitHandle);
        _mutex?.Dispose();
        _mutex = null;
    }

    private sealed class KernelHandle : WaitHandle
    {
        public KernelHandle(SafeWaitHandle handle) => SafeWaitHandle = handle;
    }

    // Session-local objects. Interactive tokens can only wait and signal.
    // The medium integrity label allows a normal launch to notify an elevated owner.
    private static KernelHandle CreateObject(string name, bool isEvent)
    {
        const uint synchronize = 0x00100000;
        const uint modifyEvent = 0x0002;
        uint rights = isEvent ? synchronize | modifyEvent : synchronize;
        string acl = $"D:P(A;;0x{rights:X};;;IU)S:(ML;;NW;;;ME)";
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(acl, 1, out var descriptor, out _))
            throw new Win32Exception();
        try
        {
            var attributes = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), Descriptor = descriptor };
            SafeWaitHandle handle = isEvent
                ? CreateEventExW(ref attributes, name, 0, rights)
                : CreateMutexExW(ref attributes, name, 0, rights);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                handle.Dispose();
                if (error == 5) throw new UnauthorizedAccessException();
                throw new Win32Exception(error);
            }
            return new KernelHandle(handle);
        }
        finally
        {
            LocalFree(descriptor);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public IntPtr Descriptor;
        public int Inherit;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string text, uint revision, out IntPtr descriptor, out uint length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeWaitHandle CreateMutexExW(ref SecurityAttributes attributes, string name, uint flags, uint rights);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeWaitHandle CreateEventExW(ref SecurityAttributes attributes, string name, uint flags, uint rights);

    [DllImport("kernel32.dll")]
    private static extern bool ReleaseMutex(SafeWaitHandle handle);

    [DllImport("kernel32.dll")]
    private static extern bool SetEvent(SafeWaitHandle handle);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr pointer);
}
