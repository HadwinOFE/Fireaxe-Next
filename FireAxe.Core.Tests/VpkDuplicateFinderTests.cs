extern alias Gui;

using System.Security.Cryptography;
using Xunit;
using FinderModel = Gui::FireAxe.ViewModels.VpkDuplicateFinderViewModel;

namespace FireAxe.Core.Tests;

public sealed class VpkDuplicateFinderTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    public void Dispose() => _dir.Dispose();

    private sealed class Observer(Action<VpkDuplicateScanProgress> callback) : IProgress<VpkDuplicateScanProgress>
    {
        public void Report(VpkDuplicateScanProgress value) => callback(value);
    }

    private VpkDuplicateTarget Target(string name, byte[]? bytes)
    {
        var path = Path.Join(_dir.Path, name + ".vpk");
        if (bytes != null) File.WriteAllBytes(path, bytes);
        return new(Guid.NewGuid(), name, name, path, true, false);
    }

    [Fact]
    public async Task OnlyHashesSizeCandidatesAndCountsEachPathOnce()
    {
        var a = Target("a", [1, 2, 3]);
        var alias = a with { AddonId = Guid.NewGuid(), FilePath = Path.Join(_dir.Path, ".", "a.vpk") };
        var progress = new List<VpkDuplicateScanProgress>();
        var report = await VpkDuplicateFinder.ScanAsync([a, alias, Target("b", [1, 2, 3]),
            Target("c", [1, 2, 4]), Target("unique", [1]), Target("d", [5, 6]), Target("e", [5, 6]), Target("f", [5, 6])],
            new Observer(progress.Add));
        Assert.False(report.WasCancelled);
        Assert.Equal(8, report.TotalScannedAddons);
        Assert.Equal(6, report.SizeCandidateFiles);
        Assert.Equal(2, report.DuplicateGroupCount);
        Assert.Equal(5, report.DuplicateFileCount);
        Assert.Equal(7, report.ReclaimableBytes);
        Assert.Equal(4, report.Groups[0].ReclaimableBytes);
        var group = report.Groups[1];
        Assert.Equal(Convert.ToHexString(SHA256.HashData(new byte[] { 1, 2, 3 })), group.Sha256);
        Assert.Equal(2, group.Items.Length);
        Assert.Equal(3, group.Items.Sum(f => f.Addons.Length));
        Assert.DoesNotContain(progress, p => p.Phase == VpkDuplicatePhase.Hashing && p.CurrentFileName == "unique.vpk");
        Assert.Equal(15, progress[^1].BytesHashed);
        Assert.Equal(15, progress[^1].TotalCandidateBytes);
        Assert.Equal(6, progress[^1].ProcessedFiles);
    }

    [Fact]
    public async Task MissingLockedAndDifferentContentDoNotCreateGroups()
    {
        var locked = Target("locked", [9]);
        using var hold = File.Open(locked.FilePath!, FileMode.Open, FileAccess.Read, FileShare.None);
        var report = await VpkDuplicateFinder.ScanAsync([locked, Target("missing", null), Target("left", [1]), Target("right", [2])]);
        Assert.Empty(report.Groups);
        Assert.Equal(2, report.SkippedFiles.Length);
        Assert.Equal(2, report.SizeCandidateFiles);
    }

    [Fact]
    public async Task CancelDuringStreamingLeavesSourcesUntouched()
    {
        using var stop = new CancellationTokenSource();
        var content = new byte[5 * 1024 * 1024];
        var files = new[] { Target("first", content), Target("second", content) };
        var times = files.Select(t => File.GetLastWriteTimeUtc(t.FilePath!)).ToArray();
        var report = await VpkDuplicateFinder.ScanAsync(files, new Observer(p =>
        {
            if (p.BytesHashed > 0 && p.ProcessedFiles == 0) stop.Cancel();
        }), stop.Token);
        Assert.True(report.WasCancelled);
        Assert.Empty(report.Groups);
        Assert.Equal(times, files.Select(t => File.GetLastWriteTimeUtc(t.FilePath!)));
        foreach (var item in files)
        {
            using var input = File.OpenRead(item.FilePath!);
            Assert.Equal(SHA256.HashData(content), SHA256.HashData(input));
        }
    }

    private AddonRoot CreateRoot() => new()
    {
        DirectoryPath = _dir.Path, TaskScheduler = TaskScheduler.Default,
        HttpClient = new HttpClient(new StubHttpMessageHandler()), DownloadService = new FakeDownloadService()
    };

    [Fact]
    public async Task RevealIsGuardedByFileExistence()
    {
        await using var root = CreateRoot();
        var target = Target("missing", null);
        var mod = new FinderModel.DuplicateModModel(root, target);
        Assert.False(mod.CanReveal);
        mod.RevealInExplorer();
        Assert.False(File.Exists(target.FilePath));
        File.WriteAllBytes(target.FilePath!, [1]);
        Assert.True(mod.CanReveal);
        var absent = new FinderModel.DuplicateModModel(root, target with { FilePath = null });
        Assert.False(absent.CanReveal);
        absent.RevealInExplorer();
    }

    [Fact]
    public async Task ManualStartAndFilterPreserveGroupContext()
    {
        await using var root = CreateRoot();
        using var block = root.BlockAutoCheck();
        using var model = new FinderModel(root);
        Assert.False(model.Busy);
        Assert.Null(model.Report);
        foreach (var name in new[] { "Alpha", "Other" })
        {
            var addon = AddonNode.Create<LocalVpkAddon>(root);
            addon.Name = name;
            addon.IsEnabled = name == "Alpha";
            File.WriteAllBytes(addon.VpkFilePath!, [7, 8]);
        }
        await model.StartAsync();
        Assert.True(model.HasReport);
        Assert.False(model.Busy);
        model.Search = "absent";
        Assert.Empty(model.Groups);
        model.Search = "alpha";
        var group = Assert.Single(model.Groups);
        Assert.Equal(2, group.Mods.Length);
        Assert.Single(group.Mods, m => !m.Item.IsEnabledInHierarchy);
        model.Search = group.Hash[..10];
        Assert.Single(model.Groups);
        model.Search = "";
        Assert.Single(model.Groups);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelOrDisposeWhileStarting(bool dispose)
    {
        await using var root = CreateRoot();
        using var block = root.BlockAutoCheck();
        using var model = new FinderModel(root);
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(model.Busy) || !model.Busy) return;
            if (dispose) model.Dispose();
            else model.Cancel();
        };
        await model.StartAsync();
        Assert.False(model.Busy);
        if (dispose) Assert.Null(model.Report);
        else Assert.True(model.Report!.WasCancelled);
    }
}
