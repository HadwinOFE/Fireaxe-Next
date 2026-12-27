using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using FireAxe.ViewModels;
using FireAxe.Views;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace FireAxe;

public partial class App : Application
{
    public const string LegacyDocumentDirectoryName = "FireAxe";
    public const string DocumentDirectoryName = "FireAxe Next";
    public static DocumentDirectoryMigrationResult? InitialMigrationResult { get; internal set; }

    public static string GetLegacyDocumentDirectoryPath()
        => Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), LegacyDocumentDirectoryName);

    private ServiceProvider? _services;

    private string _documentDirectoryPath;

    private bool _isShuttingDown = false;

    private bool _checkingShutdown;

    public App() : this(GetDocumentDirectoryPath())
    {
    }

    internal App(string documentDirectoryPath)
    {
        _documentDirectoryPath = documentDirectoryPath;
        Directory.CreateDirectory(_documentDirectoryPath);
    }

    public static string GetDocumentDirectoryPath()
        => Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), DocumentDirectoryName);

    public static string GetLogDirectoryPath()
        => Path.Join(GetDocumentDirectoryPath(), "Logs");

    //public static new App Current => (App?)Application.Current ?? throw new InvalidOperationException("The App.Current is null.");

    public IServiceProvider Services => _services ?? throw new InvalidOperationException($"{nameof(Services)} is not set.");

    public string DocumentDirectoryPath => _documentDirectoryPath;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var services = new ServiceCollection()
                .AddSingleton(this)
                .AddSingleton<MainWindowViewModel>()
                .AddSingleton<AppSettings>()
                .AddSingleton<DownloadItemListViewModel>()
                .AddSingleton<SaveManager>()
                .AddSingleton<IAppWindowManager, AppWindowManager>()
                .AddSingleton<IProxyGenerationProvider>(services => services.GetRequiredService<AppSettings>().Routes)
                .AddSingleton<IDownloadService>(services => services.GetRequiredService<AppSettings>().CreateDownloadService())
                .BuildServiceProvider();

            _services = services;

            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            desktop.ShutdownRequested += (_, args) =>
            {
                if (!_isShuttingDown)
                {
                    args.Cancel = true;
                    BeginShutdown(desktop, restart: false);
                }
            };

            AppSettings appSettings;
            using (PerformanceLog.Measure("settings"))
            {
                appSettings = services.GetRequiredService<AppSettings>();
            }
            CultureManager.Instance.SetCurrentCulture(appSettings.Language);

            DialogAnimation.Register(() => appSettings.IsUiAnimationEnabled);
            DialogAnimation.ApplySetting(this, appSettings.IsUiAnimationEnabled);
            Motion.Register(() => appSettings.IsUiAnimationEnabled, () => appSettings.IsPropertyPanelAnimationEnabled);
            appSettings.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(AppSettings.IsUiAnimationEnabled))
                {
                    DialogAnimation.ApplySetting(this, appSettings.IsUiAnimationEnabled);
                    Motion.NotifySettingChanged(appSettings.IsUiAnimationEnabled);
                }
                else if (e.PropertyName == nameof(AppSettings.IsPropertyPanelAnimationEnabled))
                {
                    Motion.NotifyPropertyPanelSettingChanged(
                        appSettings.IsUiAnimationEnabled && appSettings.IsPropertyPanelAnimationEnabled);
                }
            };

            var mainWindowViewModel = services.GetRequiredService<MainWindowViewModel>();
            var mainWindow = services.GetRequiredService<IAppWindowManager>().CreateMainWindow(mainWindowViewModel);
            desktop.MainWindow = mainWindow;
            mainWindow.Closing += (_, args) =>
            {
                if (!_isShuttingDown)
                {
                    args.Cancel = true;
                    BeginShutdown(desktop, restart: false);
                }
            };
            var saveManager = services.GetRequiredService<SaveManager>();
            saveManager.Register(appSettings);
            saveManager.Register(mainWindowViewModel);
            mainWindow.Show();
            AppMutex.Listen(() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!_isShuttingDown) mainWindow.RestoreAndActivate();
            }));
            if (!appSettings.CanSave)
            {
                _ = CommonMessageBoxes.ShowError(mainWindow, FireAxe.Resources.Texts.SettingsWriteProtected);
            }
            else if (appSettings.Proxy.Invalid)
            {
                _ = CommonMessageBoxes.ShowError(mainWindow, appSettings.Proxy.DecryptionFailed
                    ? FireAxe.Resources.Texts.WebProxyCredentialPasswordDecryptFailed
                    : FireAxe.Resources.Texts.ProxyInvalid);
            }
            PerformanceLog.End("app-init");
            saveManager.Run();
        }

        base.OnFrameworkInitializationCompleted();
    }

    public void Restart(bool elevate = false)
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            BeginShutdown(desktop, restart: true, elevate);
    }

    internal Task ApplyUpdateAsync(Action launch)
        => ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? BeginShutdown(desktop, restart: false, applyUpdate: launch)
            : throw new InvalidOperationException("Applying an update requires a desktop application lifetime.");

    private Task BeginShutdown(IClassicDesktopStyleApplicationLifetime desktop, bool restart, bool elevate = false,
        Action? applyUpdate = null)
    {
        if (_checkingShutdown || _isShuttingDown)
        {
            return Task.CompletedTask;
        }
        _checkingShutdown = true;
        if (applyUpdate != null) return ShutdownAsync();
        // Let the original Closing event finish before displaying a dialog or closing again.
        Avalonia.Threading.Dispatcher.UIThread.Post(async () => await ShutdownAsync());
        return Task.CompletedTask;

        async Task ShutdownAsync()
        {
            EventWaitHandle? cancel = null;
            bool leaving = false;
            try
            {
                var vm = Services.GetRequiredService<MainWindowViewModel>();
                if (restart && OperatingSystem.IsWindows())
                {
                    // Get consent before draining pending deletions or saving. If
                    // preparation is cancelled, dismiss the waiting child as well.
                    string id = Guid.NewGuid().ToString("N");
                    cancel = new EventWaitHandle(false, EventResetMode.ManualReset, id);
                    if (!Program.StartNewInstance(elevate, id, vm.AddonRoot?.DirectoryPath))
                        return;
                }
                if (!await vm.PrepareToLeaveAsync(shutdown: true)) return;
                if (applyUpdate == null && desktop.MainWindow is MainWindow main) await main.StopUpdateAsync();
                applyUpdate?.Invoke();
                leaving = true;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Shutdown cancelled.");
                if (applyUpdate != null) throw;
                if (desktop.MainWindow is { } owner)
                    await CommonMessageBoxes.ShowException(owner, ex);
                return;
            }
            finally
            {
                if (leaving) Program.RestartCancellation = cancel;
                else
                {
                    cancel?.Set();
                    cancel?.Dispose();
                }
                _checkingShutdown = false;
            }

            _isShuttingDown = true;
            if (restart && !OperatingSystem.IsWindows()) Program.RestartOnExit();
            foreach (var window in desktop.Windows.ToArray())
            {
                window.Close();
            }

            new Thread(() =>
            {
                try
                {
                    Thread.Sleep(TimeSpan.FromSeconds(15));
                    Log.Warning("Application Shutdown Timeout: The application will be forcibly terminated.");
                    // The OS abandons the UI thread's mutex on forced exit.
                    Log.CloseAndFlush();
                }
                finally
                {
                    Environment.Exit(-1);
                }
            }) { IsBackground = true }.Start();

            try
            {
                await _services!.DisposeAsync();
                Log.Information("All services disposed successfully.");
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Exception occurred during disposing services.");
            }
            desktop.Shutdown();
        }
    }
}
