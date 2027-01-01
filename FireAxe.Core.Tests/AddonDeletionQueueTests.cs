extern alias Gui;
using Xunit;

namespace FireAxe.Core.Tests;

public sealed class AddonDeletionQueueTests : IAsyncLifetime
{
    private readonly TempDirectory _dir = new();
    private readonly AddonRoot _root;
    private readonly IDisposable _block;
    private int _index;

    public AddonDeletionQueueTests()
    {
        _root = new AddonRoot
        {
            TaskScheduler = TaskScheduler.Default,
            DirectoryPath = _dir.Path,
            DownloadService = new FakeDownloadService(),
            HttpClient = new HttpClient(new StubHttpMessageHandler())
        };
        _block = _root.BlockAutoCheck();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        _block.Dispose();
        await _root.DisposeAsync();
        _root.HttpClient.Dispose();
        _dir.Dispose();
    }

    private T Add<T>(AddonGroup? group = null) where T : AddonNode
    {
        var node = AddonNode.Create<T>(_root, group);
        node.Name = "Item" + ++_index;
        if (node is AddonGroup) Directory.CreateDirectory(node.FullFilePath);
        return node;
    }

    [Fact]
    public async Task ThrowingChangeHandlerDoesNotHoldLockOrInterruptCommitAndDrain()
    {
        var queue = _root.Deletions;
        var deleted = Add<RefAddonNode>();
        var kept = Add<LocalVpkAddon>();
        var notifications = new List<(bool Locked, bool Pending)>();
        queue.Changed += () => throw new InvalidOperationException("observer");
        queue.Changed += () => notifications.Add((Monitor.IsEntered(queue.SyncRoot), queue.HasPending));

        var batch = queue.Begin([deleted, kept], DeletionMode.Missing)!;
        File.WriteAllText(kept.FullFilePath, "recovered");
        Assert.True(await queue.DrainAsync());
        var result = await batch.Completion;
        Assert.Equal(1, result.Deleted);
        Assert.Equal(1, result.Skipped);
        Assert.Empty(result.Failures);
        Assert.False(deleted.IsValid);
        Assert.False(kept.IsPendingDeletion);
        Assert.Equal([(false, true), (false, false)], notifications);
    }

    [Fact]
    public async Task UndoKeepsOriginalFilesNodesReferencesAndSave()
    {
        var group = Add<AddonGroup>();
        var child = Add<LocalVpkAddon>(group);
        File.WriteAllText(child.FullFilePath, "original");
        var link = Add<RefAddonNode>();
        link.SourceAddonId = child.Id;
        var before = AddonRoot.Serialize(_root.CreateSave());
        var batch = _root.Deletions.Begin([child, group, child], DeletionMode.Permanent)!;
        Assert.True(batch.SupportsUndo);
        Assert.False(batch.Decision.IsCompleted);
        Assert.Equal(1, batch.Count);
        Assert.True(child.IsPendingDeletion);
        Assert.False(link.IsPendingDeletion);
        Assert.Null(_root.Deletions.Begin([child], DeletionMode.Recycle));
        Assert.Equal(before, AddonRoot.Serialize(_root.CreateSave()));
        Assert.True(batch.Undo());
        batch.Commit();
        Assert.True((await batch.Completion).Undone);
        Assert.False(child.IsPendingDeletion);
        Assert.Same(child, link.ActualSourceAddon);
        Assert.Equal("original", File.ReadAllText(child.FullFilePath));
        Assert.Equal(before, AddonRoot.Serialize(_root.CreateSave()));
    }

    [Fact]
    public async Task DrainWaitsForMultipleBatchesAndDoesNotReviveUndoneWork()
    {
        var one = Add<RefAddonNode>();
        var two = Add<LocalVpkAddon>();
        var three = Add<RefAddonNode>();
        var first = _root.Deletions.Begin([one], DeletionMode.Permanent)!;
        var second = _root.Deletions.Begin([two], DeletionMode.Missing)!;
        var third = _root.Deletions.Begin([three], DeletionMode.Permanent)!;
        Assert.True(third.Undo());
        using var block = _root.Deletions.BlockNew();
        Assert.True(await _root.Deletions.DrainAsync());
        Assert.True(first.Completion.IsCompletedSuccessfully);
        Assert.True(second.Completion.IsCompletedSuccessfully);
        var result = await second.Completion;
        Assert.Empty(result.Failures);
        Assert.Equal(1, result.Deleted);
        Assert.False(first.Undo());
        Assert.False(one.IsValid);
        Assert.False(two.IsValid);
        Assert.True(three.IsValid);
        Assert.Null(_root.Deletions.Begin([three], DeletionMode.Recycle));
    }

    [Fact]
    public async Task ChangedFileAndNewChildAreSkipped()
    {
        var addon = Add<LocalVpkAddon>();
        File.WriteAllText(addon.FullFilePath, "a");
        var group = Add<AddonGroup>();
        var batch = _root.Deletions.Begin([addon, group], DeletionMode.Permanent)!;
        File.WriteAllText(addon.FullFilePath, "replacement");
        var child = Add<RefAddonNode>(group);
        batch.Commit();
        var result = await batch.Completion;
        Assert.Equal(2, result.Skipped);
        Assert.True(child.IsValid);
        Assert.False(group.IsPendingDeletion);
        Assert.Equal("replacement", File.ReadAllText(addon.FullFilePath));
    }

    [Fact]
    public async Task MissingFileThatReappearsIsNotRemoved()
    {
        var addon = Add<LocalVpkAddon>();
        var batch = _root.Deletions.Begin([addon], DeletionMode.Missing)!;
        File.WriteAllText(addon.FullFilePath, "recovered");
        batch.Commit();
        Assert.Equal(1, (await batch.Completion).Skipped);
        Assert.True(addon.IsValid);
        Assert.True(File.Exists(addon.FullFilePath));
    }

    [Fact]
    public async Task RenamedAndReparentedItemsAreNotDeleted()
    {
        var group = Add<AddonGroup>();
        var one = Add<RefAddonNode>();
        var two = Add<RefAddonNode>();
        var batch = _root.Deletions.Begin([one, two], DeletionMode.Permanent)!;
        one.Name = "renamed";
        two.MoveTo(group);
        batch.Commit();
        Assert.Equal(2, (await batch.Completion).Skipped);
        Assert.True(one.IsValid);
        Assert.True(two.IsValid);
        Assert.Same(group, two.Group);
    }

    [Fact]
    public async Task RecycleCommitsWithoutAnUndoWindow()
    {
        // A reference exercises the real decision path without touching the system Recycle Bin.
        var addon = Add<RefAddonNode>();
        var batch = _root.Deletions.Begin([addon], DeletionMode.Recycle)!;
        Assert.False(batch.SupportsUndo);
        Assert.True(batch.Decision.IsCompletedSuccessfully);
        Assert.False(batch.Undo());
        Assert.Equal(1, (await batch.Completion.WaitAsync(TimeSpan.FromSeconds(5))).Deleted);
        Assert.False(addon.IsValid);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PermanentDeletionCommitsOnDismissOrExpiry(bool dismiss)
    {
        var addon = Add<LocalVpkAddon>();
        var path = addon.FullFilePath;
        File.WriteAllText(path, "test");
        var batch = _root.Deletions.Begin([addon], DeletionMode.Permanent)!;
        var notices = new Gui::FireAxe.Views.ResultNoticeQueue();
        notices.AddDeletion("test", () => batch.Undo(), batch.Commit);
        notices.Advance(0, 1, true, true);
        notices.Advance(7999, 1, true, true);
        Assert.False(batch.Decision.IsCompleted);
        Assert.True(File.Exists(path));
        if (dismiss) notices[0].Dismiss();
        else notices.Advance(1, 1, true, true);
        Assert.True(batch.Decision.IsCompleted);
        Assert.False(batch.Undo());
        Assert.Equal(1, (await batch.Completion.WaitAsync(TimeSpan.FromSeconds(5))).Deleted);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task PermanentDeletionSkipsNewFilesInsideNestedFolders()
    {
        var group = Add<AddonGroup>();
        var child = Add<AddonGroup>(group);
        var path = Path.Join(child.FullFilePath, "new.vpk");
        var batch = _root.Deletions.Begin([group], DeletionMode.Permanent)!;
        File.WriteAllText(path, "new");
        batch.Commit();
        Assert.Equal(1, (await batch.Completion).Skipped);
        Assert.True(group.IsValid);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task PermanentDeletionRechecksFileBeforeNodeDetach()
    {
        var addon = Add<LocalVpkAddon>();
        var path = addon.FullFilePath;
        File.WriteAllText(path, "before");
        var batch = _root.Deletions.Begin([addon], DeletionMode.Permanent)!;
        _root.DescendantNodeDestructionStarted += _ => File.WriteAllText(path, "replacement");
        batch.Commit();
        var result = await batch.Completion;
        Assert.Single(result.Failures);
        Assert.Equal(0, result.Deleted);
        Assert.True(addon.IsValid);
        Assert.False(addon.IsPendingDeletion);
        Assert.Equal("replacement", File.ReadAllText(path));
    }

    [Fact]
    public async Task LockedFileKeepsGroupStateAndReferenceAcrossReloadWhileSiblingIsDeleted()
    {
        if (!OperatingSystem.IsWindows()) return;
        var group = Add<AddonGroup>();
        group.IsEnabled = false;
        var locked = Add<LocalVpkAddon>(group);
        locked.IsEnabled = true;
        var sibling = Add<LocalVpkAddon>(group);
        var link = Add<RefAddonNode>();
        link.SourceAddonId = locked.Id;
        var siblingId = sibling.Id;
        var siblingPath = sibling.FullFilePath;
        File.WriteAllText(locked.FullFilePath, "locked");
        File.WriteAllText(siblingPath, "delete");
        using (File.Open(locked.FullFilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var batch = _root.Deletions.Begin([locked, sibling], DeletionMode.Permanent)!;
            batch.Commit();
            var result = await batch.Completion;
            Assert.Single(result.Failures);
            Assert.Equal(1, result.Deleted);
            Assert.False(locked.IsPendingDeletion);
            Assert.Same(locked, link.ActualSourceAddon);
            Assert.False(File.Exists(siblingPath));
            _root.Save();
        }

        await using var reopened = new AddonRoot
        {
            TaskScheduler = TaskScheduler.Default,
            DirectoryPath = _dir.Path,
            DownloadService = new FakeDownloadService(),
            HttpClient = _root.HttpClient
        };
        using var block = reopened.BlockAutoCheck();
        reopened.LoadFile();
        Assert.False(reopened.TryGetNodeById(siblingId, out _));
        Assert.True(reopened.TryGetNodeById(locked.Id, out var kept));
        Assert.Equal(group.Id, kept.Group!.Id);
        Assert.True(kept.IsEnabled);
        Assert.False(kept.IsEnabledInHierarchy);
        Assert.True(reopened.TryGetNodeById(link.Id, out var reference));
        Assert.Same(kept, Assert.IsType<RefAddonNode>(reference).ActualSourceAddon);
        Assert.Equal("locked", File.ReadAllText(kept.FullFilePath));
    }
}
