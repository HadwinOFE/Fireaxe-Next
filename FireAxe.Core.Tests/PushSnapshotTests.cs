using Xunit;
using System.Text;

namespace FireAxe.Core.Tests;

public sealed class PushSnapshotTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly AddonRoot _root;
    private readonly IDisposable _block;
    private readonly LocalVpkAddon _addon;
    private string Game => _root.GamePath;
    private string Dir => GamePathUtils.GetAddonsPath(Game);
    private string List => GamePathUtils.GetAddonListPath(Game);
    private string Snapshot => PushSnapshot.FilePath(Game);
    private string Link => Path.Join(Dir, "fireaxe_link_1.vpk");
    private string Legacy => Path.Join(Dir, "workshop_123.vpk");

    public PushSnapshotTests()
    {
        _root = new()
        {
            DirectoryPath = _temp.Path, GamePath = Path.Join(_temp.Path, "game"),
            TaskScheduler = TaskScheduler.Default, HttpClient = new HttpClient(new StubHttpMessageHandler()),
            DownloadService = new FakeDownloadService()
        };
        _block = _root.BlockAutoCheck();
        Directory.CreateDirectory(Dir);
        _addon = AddonNode.Create<LocalVpkAddon>(_root);
        _addon.Name = "Example";
        _addon.IsEnabled = true;
        Directory.CreateDirectory(Path.GetDirectoryName(_addon.FullFilePath)!);
        File.WriteAllBytes(_addon.FullFilePath, [1]);
    }

    public void Dispose()
    {
        _block.Dispose();
        _root.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _temp.Dispose();
    }

    private string[] Inventory() => Directory.EnumerateFileSystemEntries(Game, "*", SearchOption.AllDirectories)
        .Order().Select(p => p + "|" + (new FileInfo(p).LinkTarget ??
            (Directory.Exists(p) ? "" : Convert.ToBase64String(File.ReadAllBytes(p))))).ToArray();

    [Fact]
    public async Task SecondPushReplacesSnapshotAndRollbackConsumesIt()
    {
        Assert.Null(_root.TryGetLastPushSnapshot());
        _root.Push();
        var first = Assert.IsType<PushSnapshotSummary>(_root.TryGetLastPushSnapshot());
        Assert.Equal((0, 1, 0), (first.WillAddCount, first.WillRemoveCount, first.WillKeepCount));
        var bytes = File.ReadAllBytes(List);
        _addon.IsEnabled = false;
        await _root.PushAsync();
        var second = Assert.IsType<PushSnapshotSummary>(_root.TryGetLastPushSnapshot());
        Assert.Equal((1, 0, 0), (second.WillAddCount, second.WillRemoveCount, second.WillKeepCount));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(List)!, "*snapshot*"));
        var refused = await Assert.ThrowsAsync<PushRollbackRefusedException>(() => _root.RollbackPushAsync(first));
        Assert.Equal(PushRollbackRefusalReason.SnapshotChanged, refused.Reason);
        int pushed = 0;
        _root.Pushed += () => pushed++;
        Assert.Equal(1, (await _root.RollbackPushAsync(second)).RestoredLinkCount);
        Assert.Equal(1, pushed);
        Assert.Equal(bytes, File.ReadAllBytes(List));
        Assert.Equal(_addon.FullFilePath, new FileInfo(Link).LinkTarget);
        Assert.False(File.Exists(Snapshot));
        Assert.Null(_root.TryGetLastPushSnapshot());
        Assert.Equal(PushRollbackRefusalReason.MissingSnapshot,
            Assert.Throws<PushRollbackRefusedException>(() => _root.RollbackPush()).Reason);
    }

    [Fact]
    public void MissingListRestoredWithoutTouchingManualFiles()
    {
        File.WriteAllText(Legacy, "manual");
        var before = Inventory();
        _root.Push();
        _root.RollbackPush();
        Assert.Equal(before, Inventory());
    }

    [Fact]
    public void RestoresLegacyNamesRelativeLinksAndExactListBytes()
    {
        var local = Path.Join(Dir, $"local_{Guid.NewGuid():N}.vpk");
        File.CreateSymbolicLink(Legacy, Path.GetRelativePath(Dir, _addon.FullFilePath));
        File.CreateSymbolicLink(local, _addon.FullFilePath);
        File.WriteAllText(List, "\"AddonList\"\r\n{\r\n\"third.vpk\" \"0\"\r\n}\r\n", Encoding.Unicode);
        var before = Inventory();
        _root.Push();
        var summary = Assert.IsType<PushSnapshotSummary>(_root.TryGetLastPushSnapshot());
        Assert.Equal((2, 1, 1), (summary.BeforeLinkCount, summary.AfterLinkCount, summary.WillKeepCount));
        _root.RollbackPush();
        Assert.Equal(before, Inventory());
    }

    [Fact]
    public void FailedPushLeavesSnapshotAndDeploymentIntact()
    {
        _root.Push();
        var before = Inventory();
        Assert.Throws<PushRollbackException>(() => _root.Push((p, t) => File.CreateSymbolicLink(p, t),
            (_, _) => throw new IOException("test")));
        Assert.Equal(before, Inventory());
        Assert.NotNull(_root.TryGetLastPushSnapshot());
    }

    [Theory]
    [InlineData("source", PushRollbackRefusalReason.MissingSources)]
    [InlineData("list", PushRollbackRefusalReason.ListChanged)]
    [InlineData("added", PushRollbackRefusalReason.LinksChanged)]
    [InlineData("removed", PushRollbackRefusalReason.LinksChanged)]
    [InlineData("retargeted", PushRollbackRefusalReason.LinksChanged)]
    [InlineData("manual", PushRollbackRefusalReason.NameCollision)]
    [InlineData("directory", PushRollbackRefusalReason.NameCollision)]
    [InlineData("corrupt", PushRollbackRefusalReason.InvalidSnapshot)]
    public void RefusesWithoutMutation(string change, PushRollbackRefusalReason reason)
    {
        var target = Path.Join(Game, "old.vpk");
        File.WriteAllText(target, "old");
        File.CreateSymbolicLink(Legacy, target);
        _root.Push();
        switch (change)
        {
            case "source": File.Delete(target); break;
            case "list": File.WriteAllText(List, "\"AddonList\" { \"third.vpk\" \"1\" }"); break;
            case "added": File.CreateSymbolicLink(Legacy, target); break;
            case "removed": File.Delete(Link); break;
            case "retargeted": File.Delete(Link); File.CreateSymbolicLink(Link, target); break;
            case "manual": File.WriteAllText(Legacy, "manual"); break;
            case "directory": Directory.CreateDirectory(Legacy); break;
            case "corrupt": File.WriteAllText(Snapshot, "{}"); break;
        }
        var before = Inventory();
        Assert.Equal(change != "corrupt", _root.TryGetLastPushSnapshot() != null);
        var error = Assert.Throws<PushRollbackRefusedException>(() => _root.RollbackPush());
        Assert.Equal(reason, error.Reason);
        if (change == "source") Assert.Contains(target, error.Details);
        Assert.Equal(before, Inventory());
    }

    [Fact]
    public void ReadOnlySummaryRejectsMismatchedGameAndDamagedOriginalBytes()
    {
        File.WriteAllText(List, "\"AddonList\" {}");
        _root.Push();
        var json = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(Snapshot));
        foreach (var key in new[] { "Game", "BeforeListBase64", "BeforeListHash", "Version" })
        {
            var invalid = (Newtonsoft.Json.Linq.JObject)json.DeepClone();
            invalid[key] = key == "Version" ? "2" : "AAAA";
            File.WriteAllText(Snapshot, invalid.ToString());
            var before = Inventory();
            Assert.Null(_root.TryGetLastPushSnapshot());
            Assert.Equal(PushRollbackRefusalReason.InvalidSnapshot,
                Assert.Throws<PushRollbackRefusedException>(() => _root.RollbackPush()).Reason);
            Assert.Equal(before, Inventory());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InterruptedPushPublishesSnapshotOnlyAfterCommit(bool commit)
    {
        _root.Push();
        var before = Inventory();
        var previous = File.ReadAllBytes(List);
        var old = new Dictionary<string, string> { [Path.GetFileName(Link)] = _addon.FullFilePath };
        var transaction = PushRecovery.Start(Game, previous, old, []);
        transaction.Stage();
        transaction.Prepare([], "\"AddonList\" {}", FileSystemUtils.AtomicWriteAllText, DateTime.UtcNow, previous);
        if (commit) transaction.Commit();
        Assert.Equal(commit, PushRecovery.Recover(Game));
        if (!commit) Assert.Equal(before, Inventory());
        else
        {
            Assert.Equal(1, _root.TryGetLastPushSnapshot()?.WillAddCount);
            _root.RollbackPush();
            Assert.Equal(previous, File.ReadAllBytes(List));
            Assert.Equal(_addon.FullFilePath, new FileInfo(Link).LinkTarget);
        }
    }

    [Fact]
    public void CannotDiscardThirdPartyEntriesEvenWithMatchingHash()
    {
        _root.Push();
        File.WriteAllText(List, "\"AddonList\" { \"manual.vpk\" \"1\" }");
        PushSnapshot.Create(Game, DateTime.UtcNow, null, PushRecovery.Hash(File.ReadAllBytes(List)),
            File.GetLastWriteTimeUtc(List).Ticks, [], new() { [Path.GetFileName(Link)] = _addon.FullFilePath }).Publish();
        var before = Inventory();
        Assert.Equal(PushRollbackRefusalReason.UncertainList,
            Assert.Throws<PushRollbackRefusedException>(() => _root.RollbackPush()).Reason);
        Assert.Equal(before, Inventory());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InterruptedRollbackResumesOnEitherSideOfListDeletion(bool commit)
    {
        File.CreateSymbolicLink(Legacy, _addon.FullFilePath);
        var before = Inventory();
        _root.Push();
        var after = Inventory();
        var raw = File.ReadAllBytes(Snapshot);
        var snapshot = PushSnapshot.Parse(raw, Game);
        var transaction = PushRecovery.Start(Game, File.ReadAllBytes(List), snapshot.AfterLinks,
            snapshot.BeforeLinks, PushRecovery.Hash(raw));
        transaction.Stage();
        File.CreateSymbolicLink(Legacy, _addon.FullFilePath);
        transaction.PrepareRollback(null);
        if (commit) transaction.Commit();
        Assert.Equal(commit, PushRecovery.Recover(Game));
        Assert.Equal(commit ? before : after, Inventory());
    }
}
