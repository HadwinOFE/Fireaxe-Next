using Microsoft.Win32.SafeHandles;
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;

namespace FireAxe;

internal static class AppMutex
{
    private const string MutexName = "cecf873b6deb4f2790bbddd75964bbca";
    private static WaitHandle? s_mutex;
    private static KernelHandle? s_activate;
    private static RegisteredWaitHandle? s_listener;

    // Acquire and release on the main thread. A restart waits for shutdown or
    // cancellation, whereas a normal second launch only signals the owner.
    public static bool TryEnter(string? restartId)
    {
        WaitHandle? mutex = null;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // Create the event first so a launch during initialization is
                // remembered even before the owner starts its UI listener.
                s_activate = CreateObject(MutexName + ".activate", isEvent: true);
                mutex = CreateObject(MutexName, isEvent: false);
            }
            else
            {
                mutex = new Mutex(false, MutexName);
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
            s_mutex = mutex;
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            SignalOwner();
            return false;
        }
        finally
        {
            if (s_mutex == null)
            {
                mutex?.Dispose();
                s_activate?.Dispose();
                s_activate = null;
            }
        }
    }

    private static void SignalOwner()
    {
        if (s_activate != null) SetEvent(s_activate.SafeWaitHandle);
    }

    public static void Listen(Action activate)
    {
        if (s_activate != null)
            s_listener = ThreadPool.RegisterWaitForSingleObject(s_activate, (_, _) => activate(),
                null, Timeout.Infinite, executeOnlyOnce: false);
    }

    public static void Release()
    {
        s_listener?.Unregister(null);
        s_listener = null;
        s_activate?.Dispose();
        s_activate = null;
        if (s_mutex is Mutex mutex) mutex.ReleaseMutex();
        else if (s_mutex != null) ReleaseMutex(s_mutex.SafeWaitHandle);
        s_mutex?.Dispose();
        s_mutex = null;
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
