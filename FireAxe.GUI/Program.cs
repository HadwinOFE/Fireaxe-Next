using Avalonia;
using ReactiveUI.Avalonia;
using Serilog;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace FireAxe;

internal sealed class Program
{
    internal const long MaxLogFileSizeBytes = 10 * 1024 * 1024;

    private static volatile bool s_restartRequested = false;
    private static int s_exited = 0;

    internal static void RequestRestart() => s_restartRequested = true;
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static int Main(string[] args)
    {
        CultureManager.Instance.SetCurrentCulture((System.Globalization.CultureInfo?)null);
        SetupLogger();
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        Log.Information("FireAxe Next Start (Version: {Version})", AppGlobal.VersionString);
        PerformanceLog.Begin("app-init");

        try
        {
            RegisterObjectExplanations();

            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Unhandled Exception");
            CrashReporter.Run(ex);
            throw;
        }
        finally
        {
            OnExit();
        }
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace()
            .UseReactiveUI(_ => { });

    internal static void OnExit()
    {
        if (Interlocked.Exchange(ref s_exited, 1) != 0)
        {
            return;
        }
        Log.CloseAndFlush();
        AppMutex.Release();
        if (s_restartRequested)
        {
            StartNewInstance();
        }
    }

    private static void StartNewInstance()
    {
        string? processPath = Environment.ProcessPath;
        if (string.IsNullOrEmpty(processPath))
        {
            return;
        }
        string[] cmdArgs = Environment.GetCommandLineArgs();
        try
        {
            bool isDotnetHost = string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase);
            if (isDotnetHost)
            {
                var psi = new ProcessStartInfo
                {
                    FileName = processPath,
                    WorkingDirectory = AppContext.BaseDirectory,
                    UseShellExecute = false,
                };
                foreach (var arg in cmdArgs.Skip(1))
                {
                    psi.ArgumentList.Add(arg);
                }
                Process.Start(psi);
            }
            else if (OperatingSystem.IsWindows())
            {
                // UseShellExecute keeps UAC manifest (requireAdministrator) working cleanly.
                var psi = new ProcessStartInfo
                {
                    FileName = processPath,
                    WorkingDirectory = AppContext.BaseDirectory,
                    UseShellExecute = true,
                    Arguments = cmdArgs.Length > 1 ? string.Join(" ", cmdArgs.Skip(1).Select(QuoteCmdArg)) : "",
                };
                Process.Start(psi);
            }
            else
            {
                var psi = new ProcessStartInfo
                {
                    FileName = processPath,
                    WorkingDirectory = AppContext.BaseDirectory,
                    UseShellExecute = false,
                };
                foreach (var arg in cmdArgs.Skip(1))
                {
                    psi.ArgumentList.Add(arg);
                }
                Process.Start(psi);
            }
        }
        catch
        {
            // Best-effort relaunch after mutex and logger shutdown.
        }
    }

    private static string QuoteCmdArg(string arg)
    {
        if (arg.Length == 0 || arg.IndexOfAny([' ', '\t', '"']) >= 0)
        {
            return "\"" + arg.Replace("\"", "\\\"") + "\"";
        }
        return arg;
    }

    private static void SetupLogger()
    {
        // Keep the logs with the rest of the app's data (Documents/FireAxe)
        // instead of the process working directory, which for a single-file
        // build is wherever the user happened to launch the exe from.
        string logFilePath = Path.Join(App.GetLogDirectoryPath(), "Log.txt");
        Log.Logger = new LoggerConfiguration()
            .WriteTo.Console()
            .WriteTo.File(
                logFilePath,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 7,
                fileSizeLimitBytes: MaxLogFileSizeBytes,
                rollOnFileSizeLimit: true)
            .CreateLogger();
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Log.Error(e.Exception, "Unobserved task exception occurred");
    }

    private static void RegisterObjectExplanations()
    {
        var defaultManager = ObjectExplanationManager.Default;
        ExceptionExplanations.Register(defaultManager);
        AddonProblemExplanations.Register(defaultManager);
    }
}
