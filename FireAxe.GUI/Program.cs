using Avalonia;
using ReactiveUI.Avalonia;
using Serilog;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;

namespace FireAxe;

internal sealed class Program
{
    internal const long MaxLogFileSizeBytes = 10 * 1024 * 1024;

    private static bool s_restartOnExit;
    internal static EventWaitHandle? RestartCancellation { get; set; }
    internal static string? RestartDirectory { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && string.Equals(args[0], "--test-steam-anonymous", StringComparison.OrdinalIgnoreCase))
            return RouteDiagnosticsCli.TestAnonymousAsync(args[1..]).GetAwaiter().GetResult();

        if (args.Length > 0 && string.Equals(args[0], "--diagnose-routes", StringComparison.OrdinalIgnoreCase))
        {
            return RouteDiagnosticsCli.Run(args[1..]);
        }

        try
        {
            string? restartId = args is ["--restart", var id, _] && Guid.TryParseExact(id, "N", out _)
                ? id : null;
            if (!AppMutex.TryEnter(restartId)) return 0;
            if (restartId != null) RestartDirectory = args[2];

            CultureManager.Instance.SetCurrentCulture((System.Globalization.CultureInfo?)null);
            var migration = App.InitialMigrationResult = DocumentDirectoryMigration.MigrateIfNeeded();
            SetupLogger();
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
                Log.Fatal(e.ExceptionObject as Exception, "Unhandled exception (terminating: {IsTerminating})", e.IsTerminating);
            if (migration.SettingsCopied || migration.CopiedIgnoreFilesCount > 0)
                Log.Information("Migrated to {Directory}: settings copied {Copied}, {Count} conflict ignore files",
                    migration.TargetDirectoryPath, migration.SettingsCopied, migration.CopiedIgnoreFilesCount);
            if (migration.SettingsMigrationFailed)
                Log.Error(migration.SettingsError, "Could not migrate legacy settings");
            foreach (var warning in migration.Warnings)
                Log.Warning(warning, "Legacy document migration warning");
            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
            Log.Information("FireAxe Next Start (Version: {Version})", AppGlobal.VersionString);
            PerformanceLog.Begin("app-init");
            RegisterObjectExplanations();
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Unhandled Exception");
            CrashReporter.Run(ex);
            return 1;
        }
        finally
        {
            Log.CloseAndFlush();
            AppMutex.Release();
            RestartCancellation?.Dispose();
            if (s_restartOnExit)
            {
                try { StartNewInstance(false, null, null); }
                catch (Exception ex) { Console.Error.WriteLine(ex); }
            }
        }
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace()
            .UseReactiveUI(_ => { });

    internal static bool IsElevated()
    {
        if (!OperatingSystem.IsWindows()) return false;
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    internal static void RestartOnExit() => s_restartOnExit = true;

    // The replacement waits on the original mutex before it opens logs or settings.
    // Only the explicit administrator action may request a UAC prompt.
    internal static bool StartNewInstance(bool elevate, string? restartId, string? directory)
    {
        try
        {
            string path = Environment.ProcessPath ?? throw new InvalidOperationException();
            var start = new ProcessStartInfo
            {
                FileName = path,
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = OperatingSystem.IsWindows(),
            };
            if (elevate) start.Verb = "runas";
            if (string.Equals(Path.GetFileNameWithoutExtension(path), "dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
            if (restartId != null)
            {
                start.ArgumentList.Add("--restart");
                start.ArgumentList.Add(restartId);
                start.ArgumentList.Add(directory ?? "");
            }
            using var child = Process.Start(start) ?? throw new InvalidOperationException();
            return true;
        }
        catch (Win32Exception ex) when (elevate && ex.NativeErrorCode == 1223)
        {
            return false; // The user declined UAC. No shutdown work has started.
        }
    }

    private static void SetupLogger()
    {
        // Keep the logs with the rest of the app's data (Documents/FireAxe Next)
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
