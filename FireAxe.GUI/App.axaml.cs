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
using System.Threading.Tasks;

namespace FireAxe;

public partial class App : Application
{
    public const string DocumentDirectoryName = "FireAxe";

    private IServiceProvider? _services = null;

    private string _documentDirectoryPath;

    private bool _isShuttingDown = false;

    public event Action? ShutdownRequested = null;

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

                desktop.ShutdownRequested += (sender, args) =>
                {
                    if (_isShuttingDown)
                    {
                        args.Cancel = true;
                        return;
                    }
                    _isShuttingDown = true;

                    ShutdownRequested?.Invoke();

                    args.Cancel = true;

                    var windows = desktop.Windows.ToArray();
                    foreach (var window in windows)
                    {
                        window.Close();
                    }

                    services.DisposeAsync()
                        .AsTask()
                        .ContinueWith(task =>
                        {
                            if (task.Exception is { } ex)
                            {
                                Log.Error(ex, "Exception occurred during disposing services.");
                            }
                            else
                            {
                                Log.Information("All services disposed successfully.");
                            }

                            desktop.Shutdown();
                        }, TaskScheduler.FromCurrentSynchronizationContext());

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
                    }){ IsBackground = true }.Start();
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
                mainWindow.Show();
                PerformanceLog.End("app-init");

                var saveManager = services.GetRequiredService<SaveManager>();
                saveManager.Register(services.GetRequiredService<MainWindowViewModel>());
                saveManager.Register(services.GetRequiredService<AppSettings>());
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
        Services.GetRequiredService<SaveManager>().SaveAll(forceSave: true);
        Program.RequestRestart();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.TryShutdown();
        }
    }
}