using AwAUI;
using AwAUI.Platform;
using AwAUI.UI;
using FireAxe.Views;

namespace FireAxe.AwAUIApp.Platform;

internal interface IUiDispatcher
{
    bool CheckAccess();
    void Post(Action action);
    Task InvokeAsync(Action action);
}

internal enum FilePickStatus { Cancelled, Ok, Unsupported, Failed }

internal readonly record struct FilePickResult<T>(FilePickStatus Status, T? Value = default, Exception? Error = null)
{
    public bool IsOk => Status == FilePickStatus.Ok;
}

internal interface IFilePicker
{
    Task<FilePickResult<IReadOnlyList<string>>> PickFilesAsync(string title, bool multiple = true, CancellationToken ct = default);
    Task<FilePickResult<string>> PickSaveFileAsync(string title, string suggestedName, CancellationToken ct = default);
    Task<FilePickResult<string>> PickFolderAsync(string title, CancellationToken ct = default);
}

internal interface IClipboardService
{
    Task<string?> GetTextAsync(CancellationToken ct = default);
    Task<bool> SetTextAsync(string text, CancellationToken ct = default);
}

internal interface ILauncherService
{
    Task<bool> LaunchUriAsync(Uri uri, CancellationToken ct = default);
    Task<bool> RevealAsync(string path, CancellationToken ct = default);
}

internal interface IAppWindowContent : IDisposable { }

internal sealed record AppWindowSpec(string Key, string Title, int Width, int Height,
    int MinWidth, int MinHeight, AddonRoot? Root = null, Window? Owner = null, bool CompactDialog = false);

internal interface IModalWindowRouter
{
    Task<T?> ShowDialogAsync<T>(AppWindowSpec spec, Func<Action<T>, IAppWindowContent> create,
        CancellationToken ct = default);
}

internal interface IAppWindowRouter : IModalWindowRouter
{
    void OpenOrActivate(AppWindowSpec spec, Func<IAppWindowContent> create);
    void ActivateMain();
    void CloseForRoot(AddonRoot root);
}

internal interface IDialogService : IModalWindowRouter
{
    Task<bool> ConfirmAsync(string title, string message, bool destructive = false, CancellationToken ct = default);
    Task ShowMessageAsync(string title, string message, CancellationToken ct = default);
}

internal interface INoticeSink
{
    void Show(string text, Action? undo = null, bool statusBarFallback = false,
        NoticeKind kind = NoticeKind.Success, TimeSpan? duration = null, string? details = null,
        bool canDismiss = true, Action? onExpire = null);
}

internal interface IAppProfilePaths
{
    bool IsSandbox { get; }
    string RootDirectory { get; }
    string SettingsDirectory { get; }
    string LogsDirectory { get; }
    string CacheDirectory { get; }
    string WindowPlacementDirectory { get; }
    string LibrariesDirectory { get; }
}
