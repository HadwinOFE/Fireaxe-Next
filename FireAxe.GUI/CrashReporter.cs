using System;
using System.IO;
using System.Runtime.InteropServices;
using FireAxe.Resources;

namespace FireAxe;

public static class CrashReporter
{
    public static void Run(Exception ex, string? logDirectory = null, bool showDialog = true)
    {
        ArgumentNullException.ThrowIfNull(ex);
        string? log = null;
        try
        {
            string directory = logDirectory ?? App.GetLogDirectoryPath();
            Directory.CreateDirectory(directory);
            string path = Path.Join(directory, $"Crash-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}-{Environment.ProcessId}.txt");
            File.WriteAllText(path, $"""
                FireAxe Next {AppGlobal.VersionString}
                UTC {DateTime.UtcNow:O}
                {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})
                {RuntimeInformation.FrameworkDescription} ({RuntimeInformation.ProcessArchitecture})

                {ex}
                """);
            log = path;
        }
        catch
        {
            // The log directory itself may be the cause of the crash.
        }

        try
        {
            string reason = ex.GetBaseException().Message;
            if (reason.Length > 300) reason = reason[..300] + "…";
            string note = log == null ? Texts.CrashLogUnavailable : Texts.CrashReporterLogDirectoryNote.FormatNoThrow(log);
            string message = $"{Texts.CrashReporterMessageHeader}\n{reason}\n\n{note}";
            if (showDialog && Environment.UserInteractive && OperatingSystem.IsWindows() && MessageBoxW(IntPtr.Zero, message, "FireAxe Next", 0x10) != 0)
                return;
            Console.Error.WriteLine(message);
            if (log == null) Console.Error.WriteLine(ex);
        }
        catch
        {
            // Never replace the original exception with a reporting failure.
            try { Console.Error.WriteLine(ex); } catch { }
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(IntPtr owner, string message, string caption, uint type);
}
