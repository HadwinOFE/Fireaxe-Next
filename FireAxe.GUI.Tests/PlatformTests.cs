using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Threading;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Services;
using Xunit;

namespace FireAxe.AwAUIApp.Tests;

public sealed class PlatformTests
{
    private readonly HeadlessPlatform _backend = new();

    [Fact]
    public async Task PickerPreservesPathsOptionsAndOwner()
    {
        using var owner = _backend.CreateWindow(new WindowOptions());
        IFilePicker picker = new AwAuiFilePicker(new PlatformServices(_backend, owner));
        var storage = _backend.HeadlessStorageProvider;
        var first = storage.CreateFile("first.vpk");
        var second = storage.CreateFile("第二个.vpk");
        var folder = storage.CreateFolder("library");
        storage.EnqueueOpenFiles(first, second);
        storage.EnqueueSaveFile(first);
        storage.EnqueueOpenFolder(folder);

        var opened = await picker.PickFilesAsync("Open");
        Assert.Equal(FilePickStatus.Ok, opened.Status);
        Assert.Equal([first.Path, second.Path], opened.Value);
        var open = Assert.Single(storage.OpenFilesRequests);
        Assert.True(open.AllowMultiple);
        Assert.Same(owner, open.Owner);
        Assert.Equal("Open", open.Title);

        var saved = await picker.PickSaveFileAsync("Save", "export.vpk");
        Assert.True(saved.IsOk);
        Assert.Equal(first.Path, saved.Value);
        Assert.Equal("export.vpk", Assert.Single(storage.SaveFileRequests).SuggestedFileName);

        var selected = await picker.PickFolderAsync("Choose library");
        Assert.True(selected.IsOk);
        Assert.Equal(folder.Path, selected.Value);
        Assert.Same(owner, Assert.Single(storage.OpenFolderRequests).Owner);
    }

    [Fact]
    public async Task PickerSeparatesCancellationUnsupportedAndFailure()
    {
        IFilePicker picker = new AwAuiFilePicker(new PlatformServices(_backend));
        _backend.HeadlessStorageProvider.EnqueueOpenFiles(Array.Empty<StorageFile>());
        _backend.HeadlessStorageProvider.EnqueueSaveFile(null);
        _backend.HeadlessStorageProvider.EnqueueOpenFolder(null);
        Assert.Equal(FilePickStatus.Cancelled, (await picker.PickFilesAsync("Open")).Status);
        Assert.Equal(FilePickStatus.Cancelled, (await picker.PickSaveFileAsync("Save", "sample")).Status);
        Assert.Equal(FilePickStatus.Cancelled, (await picker.PickFolderAsync("Folder")).Status);
        var unsupported = new AwAuiFilePicker(PlatformServices.Detached);
        Assert.Equal(FilePickStatus.Unsupported, (await unsupported.PickFolderAsync("Folder")).Status);

        var broken = new AwAuiFilePicker(new PlatformServices(new BrokenStorageBackend(_backend)));
        var failure = await broken.PickFilesAsync("Open");
        Assert.Equal(FilePickStatus.Failed, failure.Status);
        Assert.IsType<IOException>(failure.Error);
        Assert.Null(failure.Value);
    }

    [Fact]
    public async Task ClipboardRoundTripsTextAndHandlesDeniedAccess()
    {
        IClipboardService clipboard = new AwAuiClipboardService(new PlatformServices(_backend));
        Assert.True(await clipboard.SetTextAsync("模组 · sample"));
        Assert.Equal("模组 · sample", _backend.HeadlessClipboard.Text);
        Assert.Equal("模组 · sample", await clipboard.GetTextAsync());
        _backend.HeadlessClipboard.DenyAccess = true;
        Assert.False(await clipboard.SetTextAsync("unavailable"));
        Assert.Null(await clipboard.GetTextAsync());
        Assert.Equal("模组 · sample", _backend.HeadlessClipboard.Text);
    }

    [Fact]
    public async Task LauncherUsesHeadlessBackendAndReturnsItsResult()
    {
        ILauncherService launcher = new AwAuiLauncherService(new PlatformServices(_backend));
        var uri = new Uri("https://example.invalid/workshop");
        _backend.HeadlessLauncher.Result = true;
        Assert.True(await launcher.LaunchUriAsync(uri));
        Assert.Equal(uri, Assert.Single(_backend.HeadlessLauncher.LaunchUriCalls));
        _backend.HeadlessLauncher.Result = false;
        Assert.False(await launcher.RevealAsync("sample.vpk"));
        Assert.Equal("sample.vpk", Assert.Single(_backend.HeadlessLauncher.RevealCalls));
    }

    [Fact]
    public async Task DestructiveConfirmationRequiresAnExplicitOk()
    {
        using var owner = _backend.CreateWindow(new WindowOptions());
        using var profile = new TestProfile();
        var windows = new ToolWindowManager(new AppState(), null, profile.Paths);
        IDialogService dialogs = new AwAuiDialogService(new PlatformServices(_backend, owner), windows);
        _backend.Dialogs.Enqueue(MessageBoxResult.Cancel);
        _backend.Dialogs.Enqueue(MessageBoxResult.None);
        _backend.Dialogs.Enqueue(MessageBoxResult.Ok);
        Assert.False(await dialogs.ConfirmAsync("Remove", "item", destructive: true));
        var request = Assert.Single(_backend.Dialogs.Requests);
        Assert.Same(owner, request.Owner);
        Assert.True(request.IsDestructive);
        Assert.Equal(MessageBoxButtons.OkCancel, request.Buttons);
        Assert.False(await dialogs.ConfirmAsync("Remove", "item", destructive: true));
        Assert.True(await dialogs.ConfirmAsync("Remove", "item", destructive: true));
        Assert.False(await dialogs.ConfirmAsync("Remove", "item", true, new CancellationToken(true)));
        await dialogs.ShowMessageAsync("Result", "Done");
        Assert.Equal("Done", _backend.Dialogs.Requests[^1].Message);
    }

    [Fact]
    public async Task DispatcherPostsToTheNextFrameAndPropagatesFailures()
    {
        IUiDispatcher dispatcher = new AwAuiDispatcher(_backend.Dispatcher);
        Assert.True(dispatcher.CheckAccess());
        int calls = 0;
        dispatcher.Post(() => calls++);
        Assert.Equal(0, calls);
        _backend.RunFrame();
        Assert.Equal(1, calls);
        await dispatcher.InvokeAsync(() => calls++);
        Assert.Equal(2, calls);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            dispatcher.InvokeAsync(() => throw new InvalidOperationException()));

        var queued = new AwAuiDispatcher(new OtherThreadDispatcher(_backend.Dispatcher));
        var task = queued.InvokeAsync(() => calls++);
        Assert.False(task.IsCompleted);
        _backend.RunFrame();
        await task;
        Assert.Equal(3, calls);
    }

    private sealed class OtherThreadDispatcher(IDispatcher dispatcher) : IDispatcher
    {
        public bool CheckAccess() => false;
        public void Post(Action action) => dispatcher.Post(action);
    }

    private sealed class BrokenStorageBackend(HeadlessPlatform backend) : PlatformBackend
    {
        public override string Name => "failed picker";
        public override IDispatcher Dispatcher => backend.Dispatcher;
        public override StorageProvider StorageProvider { get; } = new BrokenStorage();
        public override WindowImpl CreateWindow(WindowOptions options) => backend.CreateWindow(options);
        public override void Run() => backend.Run();
        public override void Exit() => backend.Exit();
    }

    private sealed class BrokenStorage : StorageProvider
    {
        public override Task<IReadOnlyList<StorageFile>> OpenFilesAsync(FilePickerOptions options)
            => throw new IOException("Unreadable folder");
        public override Task<StorageFile?> SaveFileAsync(FilePickerOptions options) => throw new NotSupportedException();
        public override Task<StorageFolder?> OpenFolderAsync(FilePickerOptions options) => throw new NotSupportedException();
    }
}
