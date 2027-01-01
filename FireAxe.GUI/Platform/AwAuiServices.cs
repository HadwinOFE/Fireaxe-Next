using AwAUI.UI;
using FireAxe.AwAUIApp.Services;
using FireAxe.AwAUIApp.Views;
using AwAUI.Platform;
using AwAUI.Threading;
using FireAxe.Resources;
using System.Diagnostics;

namespace FireAxe.AwAUIApp.Platform;

internal sealed class AwAuiDispatcher(IDispatcher dispatcher) : IUiDispatcher
{
    public bool CheckAccess() => dispatcher.CheckAccess();
    public void Post(Action action) => dispatcher.Post(action);

    public Task InvokeAsync(Action action)
    {
        if (CheckAccess())
        {
            try { action(); return Task.CompletedTask; }
            catch (Exception ex) { return Task.FromException(ex); }
        }

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            try { action(); completion.SetResult(); }
            catch (Exception ex) { completion.SetException(ex); }
        });
        return completion.Task;
    }
}

internal sealed class AwAuiFilePicker(PlatformServices platform) : IFilePicker
{
    public Task<FilePickResult<IReadOnlyList<string>>> PickFilesAsync(string title, bool multiple = true, CancellationToken ct = default)
        => PickAsync<IReadOnlyList<StorageFile>, IReadOnlyList<string>>(
            () => platform.Files.PickFilesAsync(new() { Title = title, Owner = platform.Owner, AllowMultiple = multiple }, ct),
            static files => files.Select(f => f.Path).ToArray());

    public Task<FilePickResult<string>> PickSaveFileAsync(string title, string suggestedName, CancellationToken ct = default)
        => PickAsync(() => platform.Files.PickSaveFileAsync(
            new() { Title = title, Owner = platform.Owner, SuggestedFileName = suggestedName }, ct), static file => file.Path);

    public Task<FilePickResult<string>> PickFolderAsync(string title, CancellationToken ct = default)
        => PickAsync(() => platform.Files.PickFolderAsync(new() { Title = title, Owner = platform.Owner }, ct),
            static folder => folder.Path);

    private async Task<FilePickResult<TResult>> PickAsync<T, TResult>(Func<Task<PickerResult<T>>> pick, Func<T, TResult> map)
    {
        if (!platform.Files.IsSupported) return new(FilePickStatus.Unsupported);
        try
        {
            var result = await pick();
            if (result.IsOk && result.Value is { } value) return new(FilePickStatus.Ok, map(value));
            return result.Status switch
            {
                PickerStatus.Cancelled => new(FilePickStatus.Cancelled),
                PickerStatus.Unsupported => new(FilePickStatus.Unsupported),
                _ => new(FilePickStatus.Failed, Error: result.Error)
            };
        }
        catch (OperationCanceledException) { return new(FilePickStatus.Cancelled); }
        catch (NotSupportedException) { return new(FilePickStatus.Unsupported); }
        catch (Exception ex) { return new(FilePickStatus.Failed, Error: ex); }
    }
}

internal sealed class AwAuiClipboardService(PlatformServices platform) : IClipboardService
{
    public Task<string?> GetTextAsync(CancellationToken ct = default)
        => platform.Clipboard.IsSupported ? platform.Clipboard.GetTextAsync(ct) : Task.FromResult<string?>(null);

    public Task<bool> SetTextAsync(string text, CancellationToken ct = default)
        => platform.Clipboard.IsSupported ? platform.Clipboard.SetTextAsync(text, ct) : Task.FromResult(false);
}

internal sealed class AwAuiLauncherService(PlatformServices platform, AppSettings? settings = null, IDialogService? dialogs = null) : ILauncherService
{
    public Task<bool> LaunchUriAsync(Uri uri, CancellationToken ct = default)
        => platform.Launcher.IsSupported ? platform.Launcher.LaunchUriAsync(uri, ct) : Task.FromResult(false);

    internal static ProcessStartInfo? CustomManager(AppSettings settings, string path)
    {
        bool openDir = Directory.Exists(path) && !string.IsNullOrWhiteSpace(settings.OpenDirectoryCustomProcessFileName)
            && !string.IsNullOrWhiteSpace(settings.OpenDirectoryCustomProcessArguments);
        string file = openDir ? settings.OpenDirectoryCustomProcessFileName : settings.ShowFileCustomProcessFileName;
        string format = openDir ? settings.OpenDirectoryCustomProcessArguments : settings.ShowFileCustomProcessArguments;
        if (string.IsNullOrWhiteSpace(file) || string.IsNullOrWhiteSpace(format)) return null;
        if (!settings.IsSandbox)
            return new ProcessStartInfo(file, string.Format(format, path.Replace('/', Path.DirectorySeparatorChar))) { UseShellExecute = false };
        if (!Path.IsPathFullyQualified(file) || file.StartsWith(@"\\", StringComparison.Ordinal)
            || !file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException(Texts.InvalidFilePath);
        return new ProcessStartInfo(file, string.Format(format, path)) { UseShellExecute = false };
    }

    public async Task<bool> RevealAsync(string path, CancellationToken ct = default)
    {
        if (settings == null || CustomManager(settings, path) is not { } command)
            return platform.Launcher.IsSupported && await platform.Launcher.RevealAsync(path, ct);
        // An imported sandbox profile cannot silently select a program to launch.
        string message = command.FileName + Environment.NewLine + command.Arguments;
        bool accepted = !settings.IsSandbox || (dialogs != null
            ? await dialogs.ConfirmAsync(Texts.ProcessFileCustomization, message, true, ct)
            : platform.Dialogs.IsSupported && await platform.Dialogs.ShowAsync(new MessageBoxOptions
            {
                Owner = platform.Owner, Kind = MessageBoxKind.Question, Buttons = MessageBoxButtons.OkCancel,
                Title = Texts.ProcessFileCustomization, Message = message
            }, ct) == MessageBoxResult.Ok);
        if (!accepted) return false;
        ct.ThrowIfCancellationRequested();
        using var process = Process.Start(command);
        return process != null;
    }
}

internal sealed class AwAuiDialogService(PlatformServices platform, IModalWindowRouter windows, Window? owner = null, AddonRoot? root = null) : IDialogService
{
    public Task<T?> ShowDialogAsync<T>(AppWindowSpec spec, Func<Action<T>, IAppWindowContent> create,
        CancellationToken ct = default) => windows.ShowDialogAsync(spec, create, ct);

    public async Task<bool> ConfirmAsync(string title, string message, bool destructive = false, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested) return false;
        if (windows is ToolWindowManager { Attached: true } native)
        {
            try
            {
                return await windows.ShowDialogAsync<bool>(new("confirm", title, 520, 160, 320, 120, root, owner, CompactDialog: true),
                    close => new FireAxeDialogContent(native.State, title, message,
                        destructive ? FireAxeDialogSemantic.Danger : FireAxeDialogSemantic.Confirm, close), ct)
                    && !ct.IsCancellationRequested;
            }
            catch (OperationCanceledException) { return false; }
        }
        if (!platform.Dialogs.IsSupported) return false;
        try
        {
            var result = await platform.Dialogs.ShowAsync(new MessageBoxOptions
            {
                Owner = platform.Owner,
                Title = title,
                Message = message,
                Kind = destructive ? MessageBoxKind.Warning : MessageBoxKind.Question,
                Buttons = MessageBoxButtons.OkCancel,
                IsDestructive = destructive
            }, ct);
            return result == MessageBoxResult.Ok && !ct.IsCancellationRequested;
        }
        catch (OperationCanceledException) { return false; }
    }

    public async Task ShowMessageAsync(string title, string message, CancellationToken ct = default)
    {
        if (windows is ToolWindowManager { Attached: true } native)
            await windows.ShowDialogAsync<bool>(new("message", title, 520, 160, 320, 120, root, owner, CompactDialog: true),
                close => new FireAxeDialogContent(native.State, title, message, title == Texts.Warning
                    ? FireAxeDialogSemantic.Warning : title == Texts.Error ? FireAxeDialogSemantic.Error : FireAxeDialogSemantic.Info, close), ct);
        else if (platform.Dialogs.IsSupported)
            await platform.Dialogs.ShowAsync(new MessageBoxOptions { Owner = platform.Owner, Title = title, Message = message }, ct);
    }
}
