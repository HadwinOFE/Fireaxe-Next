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
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;

namespace FireAxe;

public partial class App : Application
{
    public const string DocumentDirectoryName = "FireAxe";

    private ServiceProvider? _services;

    private string _documentDirectoryPath;

    private bool _isShuttingDown = false;

    private bool _checkingShutdown;

    public App()
    {
        _documentDirectoryPath = GetDocumentDirectoryPath();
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
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;

            if (AppMutex.TryEnter())
            {
                var services = new ServiceCollection()
                    .AddSingleton(this)
                    .AddSingleton<MainWindowViewModel>()
                    .AddSingleton<AppSettings>()
                    .AddSingleton<DownloadItemListViewModel>()
                    .AddSingleton<SaveManager>()
                    .AddSingleton<IAppWindowManager, AppWindowManager>()
                    .AddSingleton<IDownloadService, DownloadService>(
                        services => new DownloadService(services.GetRequiredService<AppSettings>().GetDownloadServiceSettings()))
                    .AddSingleton<HttpClient>(services =>
                    {
                        var appSettings = services.GetRequiredService<AppSettings>();
                        var socketsHttpHandler = new SocketsHttpHandler
                        {
                            AutomaticDecompression = DecompressionMethods.All,
                            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
                            MaxConnectionsPerServer = 16,
                        };
                        if (appSettings.GetWebProxy() is { } webProxy)
                        {
                            socketsHttpHandler.UseProxy = true;
                            socketsHttpHandler.Proxy = webProxy;
                        }
                        var httpClient = new HttpClient(socketsHttpHandler)
                        {
                            Timeout = TimeSpan.FromSeconds(30),
                        };
                        httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("FireAxe-Next", AppGlobal.VersionString));
                        httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(".NET", null));
                        return httpClient;
                    })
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
                if (!appSettings.CanSave)
                {
                    _ = CommonMessageBoxes.ShowError(mainWindow, FireAxe.Resources.Texts.SettingsWriteProtected);
                }
                PerformanceLog.End("app-init");
                saveManager.Run();
            }
            else
            {
                var messageWindow = new AppAlreadyRunningMessageWindow();
                desktop.MainWindow = messageWindow;
                messageWindow.Show();
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    public void Restart()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            BeginShutdown(desktop, restart: true);
        }
    }

    private void BeginShutdown(IClassicDesktopStyleApplicationLifetime desktop, bool restart)
    {
        if (_checkingShutdown || _isShuttingDown)
        {
            return;
        }
        _checkingShutdown = true;
        // Let the original Closing event finish before displaying a dialog or closing again.
        Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var vm = Services.GetRequiredService<MainWindowViewModel>();
                if (!await vm.PrepareToLeaveAsync(shutdown: true))
                {
                    return;
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Shutdown cancelled while saving changes.");
                return;
            }
            finally
            {
                _checkingShutdown = false;
            }

            _isShuttingDown = true;
            if (restart)
            {
                Program.RequestRestart();
            }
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
                    Program.OnExit();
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
        });
    }
}