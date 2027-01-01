using System.ComponentModel;
using System.Diagnostics;
using Serilog;
using AwAUI;
using AwAUI.Css;
using AwAUI.Desktop;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Themes.Fluent;
using AwAUI.UI;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Services;
using FireAxe.AwAUIApp.Theme;
using FireAxe.AwAUIApp.Views;
using Newtonsoft.Json;

namespace FireAxe;

internal static class AppSettingsExtensions
{
    internal static string UserAgent => $"FireAxe-Next/{AppGlobal.VersionString} .NET";
}

internal sealed class FireAxeApplication(
    LibrarySession session,
    AppState state,
    ToolWindowManager toolWindows,
    MainAppShell shell,
    Bitmap? appIcon,
    StyleSheet fluentSheet,
    StyleSheet fireAxeSheet,
    bool smoke, AppMutex? instance, Action? windowShown = null, Task? desktopExit = null) : Application
{
    public override void Initialize()
    {
        AddStyleSheet(fluentSheet);
        AddStyleSheet(fireAxeSheet);
        MainWindowOptions = new WindowOptions
        {
            Title = session.Title,
            Size = new Size(1145, 700),
            MinWidth = 760,
            MinHeight = 460,
            StartupLocation = smoke ? WindowStartupLocation.Manual : WindowStartupLocation.CenterScreen,
            Position = smoke ? new Point(-30000, -30000) : null,
            ShowInTaskbar = !smoke,
            ShowActivated = !smoke,
            Theme = state.Dark ? WindowTheme.Dark : WindowTheme.Light,
            TitleBarColor = state.Dark ? Color.FromRgb(0x2A, 0x2A, 0x2B) : Color.FromRgb(0xF7, 0xF8, 0xFA),
            TitleBarTextColor = state.Dark ? Color.FromRgb(0xE5, 0xE6, 0xEB) : Color.FromRgb(0x1D, 0x21, 0x29),
            Icon = appIcon
        };
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (Lifetime is not DesktopApplicationLifetime desktop) return;
        var mainWin = new Window(MainWindowOptions) { Key = "main", Content = shell };
        desktop.MainWindow = mainWin;
        toolWindows.AttachMain(mainWin, WindowManager!, session.Settings);
        if (windowShown != null) mainWin.Opened += _ => windowShown();
        mainWin.ClosingRequested += e =>
        {
            if (e.Cancel || shell.CanClose) return;
            e.Cancel = true;
            mainWin.Host?.Dispatcher?.Post(() => _ = shell.CloseWindowAsync(mainWin));
        };
        mainWin.Closed += _ =>
        {
            if (!smoke && desktopExit != null)
                new Thread(() => WatchShutdown(desktopExit)) { IsBackground = true, Name = "Shutdown watchdog" }.Start();
            desktop.Shutdown();
        };
        mainWin.Show();
        instance?.Listen(() => mainWin.Host?.Dispatcher?.Post(() =>
        {
            if (mainWin.IsClosed) return;
            toolWindows.ActivateMain();
            if (!mainWin.IsModalBlocked)
                toolWindows.OpenOrActivate(new("already-running", "FireAxe Next", 500, 230, 380, 180),
                    () => new AppAlreadyRunningMessageWindow(state));
        }));
    }

    private static void WatchShutdown(Task desktopExit)
    {
        if (desktopExit.Wait(TimeSpan.FromSeconds(15))) return;
        try
        {
            Log.Warning("Desktop shutdown timed out after 15 seconds. Forcing exit.");
            Log.CloseAndFlush();
        }
        finally { Environment.Exit(-1); }
    }
}

internal static class Program
{
    internal const long MaxLogFileSizeBytes = 10 * 1024 * 1024;
    internal static string? RestartDirectory { get; private set; }
    private static EventWaitHandle? _restartCancellation;
    internal static string? RestartId(string[] args) =>
        args is ["--restart", var id, ..] && Guid.TryParseExact(id, "N", out _) ? id : null;

    internal static RenderCacheOptions CreateRenderCacheOptions(AppRendererMode mode) =>
        mode == AppRendererMode.Software
            ? new RenderCacheOptions { MaxRasterImageCacheBytes = 24L * 1024 * 1024 }
            : new RenderCacheOptions();

    internal static AppRendererMode ResolveRendererMode(AppRendererMode? cliOverride, AppSettings settings) =>
        cliOverride ?? settings.RendererMode;

    internal static void CancelRestart()
    {
        _restartCancellation?.Set();
        _restartCancellation?.Dispose();
        _restartCancellation = null;
    }

    internal static bool RestartElevated(LibrarySession session)
    {
        if (!OperatingSystem.IsWindows() || Environment.ProcessPath is not { } exe) return false;
        var request = new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" };
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            request.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
        string id = Guid.NewGuid().ToString("N");
        request.ArgumentList.Add("--restart");
        request.ArgumentList.Add(id);
        if (!session.IsSandbox)
            request.ArgumentList.Add(session.DirectoryPath ?? "");
        else
        {
            request.ArgumentList.Add("--data-dir");
            request.ArgumentList.Add(session.Profile.RootDirectory);
            request.ArgumentList.Add("--synthetic-count");
            request.ArgumentList.Add(session.SyntheticCount!.Value.ToString());
            if (session.Online) request.ArgumentList.Add("--online-workshop");
        }
        var args = Environment.GetCommandLineArgs();
        int renderer = Array.LastIndexOf(args, "--renderer");
        if (renderer >= 0 && renderer + 1 < args.Length && args[renderer + 1] is "gpu" or "software")
        {
            request.ArgumentList.Add("--renderer");
            request.ArgumentList.Add(args[renderer + 1]);
        }
        CancelRestart();
        _restartCancellation = new EventWaitHandle(false, EventResetMode.ManualReset, id);
        try
        {
            using var child = Process.Start(request);
            if (child != null) return true;
            CancelRestart();
            return false;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            CancelRestart();
            return false;
        }
        catch { CancelRestart(); throw; }
    }

    [STAThread]
    private static int Main(string[] args) => Run(args, Console.Out, desktopEntry: true);

    internal static int Run(string[] args, TextWriter output, Action<AwAppBuilder>? configure = null, bool desktopEntry = false)
    {
        if (args.Length > 0 && args[0].Equals("--test-steam-anonymous", StringComparison.OrdinalIgnoreCase))
            return RouteDiagnosticsCli.TestAnonymousAsync(args[1..]).GetAwaiter().GetResult();
        if (args.Length > 0 && args[0].Equals("--diagnose-routes", StringComparison.OrdinalIgnoreCase))
            return RouteDiagnosticsCli.Run(args[1..]);
        if (args is ["--smoke-trim", "--data-dir", var smokeRoot])
        {
            try { TrimSmoke.Run(new SandboxProfilePaths(smokeRoot), output); return 0; }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }

        var restartId = RestartId(args);
        RestartDirectory = restartId != null && args.Length >= 3 && !args[2].StartsWith("--", StringComparison.Ordinal)
            ? args[2] : null;
        using var process = Process.GetCurrentProcess();
        var start = process.StartTime.ToUniversalTime();
        var timer = Stopwatch.StartNew();
        double offset = (DateTime.UtcNow - start).TotalMilliseconds;

        AppRendererMode? rendererOverride = null;
        bool online = false;
        int smokeExitMs = 0;
        int? syntheticCount = null;
        bool smokeRequested = false, unattended = false;
        AppMutex? instance = null;
        string? dataDir = null;
        IAppProfilePaths? profile = null;
        BenchmarkRun? benchmark = null;

        void RecordCrash(Exception ex)
        {
            benchmark?.RecordError();
            Serilog.Log.Fatal(ex, "Unhandled exception");
            if (profile != null) CrashReporter.Run(ex, profile.LogsDirectory, !unattended);
            else Console.Error.WriteLine(ex);
        }

        void Unhandled(object sender, UnhandledExceptionEventArgs e)
        {
            if (e.ExceptionObject is Exception ex) RecordCrash(ex);
        }

        void Unobserved(object? sender, UnobservedTaskExceptionEventArgs e) => Serilog.Log.Error(e.Exception, "Unobserved task exception");

        void Log(string key, object? value = null)
        {
            using var text = new StringWriter();
            using var writer = new JsonTextWriter(text) { StringEscapeHandling = StringEscapeHandling.EscapeNonAscii };
            writer.WriteStartObject();
            writer.WritePropertyName(key);
            writer.WriteValue(value ?? Math.Round(offset + timer.Elapsed.TotalMilliseconds, 2));
            writer.WriteEndObject();
            output.WriteLine(text);
        }

        try
        {
            for (int i = restartId == null ? 0 : RestartDirectory == null ? 2 : 3; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--bench-startup" or "--auto-exit-ms" or "--bench-scroll" or "--bench-memory" or "--bench-soak-seconds":
                        (benchmark ??= new BenchmarkRun(output)).Parse(args, ref i);
                        break;
                    case "--online-workshop":
                        online = true;
                        break;
                    case "--renderer":
                        rendererOverride = (++i < args.Length ? args[i] : null) switch
                        {
                            "software" => AppRendererMode.Software,
                            "gpu" => AppRendererMode.Hardware,
                            _ => throw new ArgumentException("Invalid --renderer")
                        };
                        break;
                    case "--smoke-exit-ms":
                        smokeRequested = true;
                        smokeExitMs = int.Parse(args[++i]);
                        ArgumentOutOfRangeException.ThrowIfNegative(smokeExitMs);
                        break;
                    case "--synthetic-count":
                        syntheticCount = int.Parse(args[++i]);
                        break;
                    case "--data-dir":
                        dataDir = args[++i];
                        break;
#if DEBUG
                    case "--devtools":
                        break;
#endif
                    default:
                        throw new ArgumentException($"Unknown argument: {args[i]}");
                }
            }

            int count = syntheticCount ?? 200;
            bool sandbox = dataDir != null || syntheticCount != null || benchmark != null || smokeRequested;
            unattended = smokeExitMs > 0 || benchmark != null;
            benchmark?.Validate(count, online || smokeExitMs != 0 || restartId != null);
            instance = unattended ? null : sandbox ? new AppMutex("FireAxeNext_AwAUI_Sandbox_Mutex") : new AppMutex();
            if (instance != null && !instance.TryEnter(restartId)) return 0;
            if (benchmark != null)
            {
                dataDir ??= Path.Join(Path.GetTempPath(), "FireAxeAwAUISandbox", Guid.NewGuid().ToString("N"));
                Log("process_start_ms", 0);
                Log("app_init_ms");
            }
            profile = sandbox ? new SandboxProfilePaths(dataDir) : new ProductionProfilePaths();
            var migration = App.InitialMigrationResult = sandbox ? null : DocumentDirectoryMigration.MigrateIfNeeded();
            var logger = new LoggerConfiguration()
                .WriteTo.File(Path.Join(profile.LogsDirectory, "Log.txt"), rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: 7, fileSizeLimitBytes: MaxLogFileSizeBytes, rollOnFileSizeLimit: true);
            if (!unattended) logger.WriteTo.Console();
            Serilog.Log.Logger = logger.CreateLogger();
            if (migration != null)
            {
                Serilog.Log.Information("Migrated to {Directory}: settings copied {Copied}, {Count} ignore files",
                    migration.TargetDirectoryPath, migration.SettingsCopied, migration.CopiedIgnoreFilesCount);
                if (migration.SettingsMigrationFailed)
                    Serilog.Log.Error(migration.SettingsError, "Could not migrate legacy settings");
                foreach (var warning in migration.Warnings)
                    Serilog.Log.Warning(warning, "Legacy document migration warning");
            }
            _ = ProductionText.Explanations;
            AppDomain.CurrentDomain.UnhandledException += Unhandled;
            TaskScheduler.UnobservedTaskException += Unobserved;
            using var session = sandbox ? LibrarySession.OpenSandbox(profile, count, online: online && !smokeRequested)
                : LibrarySession.OpenProduction(profile, RestartDirectory, deferUntilMounted: true);
            if (benchmark != null) Log("data_loaded_ms");
            var effectiveRenderer = ResolveRendererMode(rendererOverride, session.Settings);
            var state = new AppState { ActiveRenderer = effectiveRenderer };
            state.Load(session.Settings, true);
            using var appIcon = IconLoader.TryLoadAppIcon();
            var fluentSheet = FluentTheme.StyleSheet;
            var fireAxeSheet = FireAxeTheme.CreateStyleSheet();
            var toolWindows = new ToolWindowManager(state, appIcon, profile, unattended);
            using var shell = new MainAppShell(session, state, toolWindows, Log,
                flatten: benchmark != null || smokeExitMs > 0 && count >= 5000, unattended: unattended);
            shell.Resize(1145, 700);
            if (benchmark != null) shell.BenchmarkError = RecordCrash;

            bool mainHooked = false;
            using var builder = AwAppBuilder.Create()
#if DEBUG
                .UseDevToolsPanel()
#endif
                .UseSynchronizationContext(true)
                .UseShutdownMode(ShutdownMode.OnExplicitShutdown)
                .ConfigureHost(host =>
                {
                    host.Root.UnhandledError += error => RecordCrash(error.Exception);
                    FireAxeTheme.ApplyVariant(host, state.Dark);
                    if (mainHooked) return;
                    mainHooked = true;
                    Log("renderer", host.BackendName);
                    // A hidden Windows launcher can suppress the first native ShowWindow call.
                    // Request an off-screen frame without taking focus or exposing the smoke window.
                    if (unattended)
                        host.Dispatcher!.Post(() =>
                        {
                            if (!host.Window.IsVisible) host.Window.Show();
                            host.RequestFrame();
                        });
                    bool shown = false, frame = false;
                    host.FrameCompleted += h =>
                    {
                        if (!shown && h.Window.IsVisible)
                        {
                            shown = true;
                            if (benchmark == null) Log("window_shown_ms");
                            if (smokeExitMs > 0)
                            {
                                var clock = h.Root.Clock ?? UIClock.CreateSystem(h.Dispatcher!);
                                var exit = clock.Schedule(TimeSpan.FromMilliseconds(smokeExitMs), () =>
                                {
                                    if (h.TopLevel is { } main) main.Close();
                                    else h.Window.Close();
                                });
                                h.Closed += _ => exit.Dispose();
                            }
                        }
                        if (shown && !frame && h.LastFrame.Rendered)
                        {
                            frame = true;
                            Log("first_frame_ms");
                            Log("realized_rows", shell.RealizedRows);
                            Log("texts_file", FireAxe.Resources.Texts.File);
                            if (benchmark != null)
                                h.Dispatcher!.Post(() => benchmark.Start(h, shell, toolWindows, count, RecordCrash));
                        }
                        shell.Resize(h.Root.ViewportSize.Width, h.Root.ViewportSize.Height);
                    };
                });

            if (effectiveRenderer == AppRendererMode.Hardware) builder.UseGpuRenderer(true);
            else builder.UseSoftwareRenderer();
            builder.UseRenderCacheOptions(CreateRenderCacheOptions(effectiveRenderer));
            configure?.Invoke(builder);

            // Only the executable entry point owns process termination, never a headless host.
            var desktopExit = desktopEntry && !unattended ? new TaskCompletionSource() : null;
            var app = new FireAxeApplication(session, state, toolWindows, shell, appIcon, fluentSheet, fireAxeSheet,
                unattended, instance, benchmark == null ? null : () => Log("window_shown_ms"), desktopExit?.Task);
            int result;
            try { result = builder.RunApplication(app, args); }
            finally { desktopExit?.TrySetResult(); }
            return result != 0 ? result : benchmark?.ExitCode ?? 0;
        }
        catch (Exception ex)
        {
            RecordCrash(ex);
            return 1;
        }
        finally
        {
            _restartCancellation?.Dispose();
            _restartCancellation = null;
            AppDomain.CurrentDomain.UnhandledException -= Unhandled;
            TaskScheduler.UnobservedTaskException -= Unobserved;
            Serilog.Log.CloseAndFlush();
            instance?.Dispose();
        }
    }
}
