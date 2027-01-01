extern alias Gui;

using System.Text;
using SteamDatabase.ValvePak;
using Xunit;
using FileModel = Gui::FireAxe.AwAUIApp.Services.ConflictFile;
using BatchModel = Gui::FireAxe.AwAUIApp.Services.ConflictBatchViewModel;
using Texts = Gui::FireAxe.Resources.Texts;

namespace FireAxe.Core.Tests;

public sealed class VpkConflictBatchTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    public void Dispose() => _temp.Dispose();

    private static void Write(string path, string first, string second)
    {
        using var pak = new Package();
        pak.AddFile("scripts/a.txt", Encoding.UTF8.GetBytes(first));
        pak.AddFile("scripts/b.cfg", Encoding.UTF8.GetBytes(second));
        pak.Write(path);
    }

    private ConflictParticipant Create(string name, string first, string second)
    {
        var path = Path.Join(_temp.Path, name + ".vpk");
        Write(path, first, second);
        return new(Guid.NewGuid(), name, true, 0, path);
    }

    [Fact]
    public async Task FingerprintsAndBudgetAcrossFiles()
    {
        ConflictParticipant[] mods = [Create("one", "abc", "xyz"), Create("two", "abc", "xyz")];
        var cache = new VpkConflictComparisonCache();
        var batch = new VpkConflictBatch(cache, 6);
        var first = await batch.CheckAsync("scripts/a.txt", mods, false, default);
        Assert.Equal(6, first!.HashBytes);
        var second = await batch.CheckAsync("scripts/b.cfg", mods, false, default);
        Assert.All(second!.Entries, e => Assert.True(e.MetadataOnly));
        Assert.Equal(ConflictContentComparisonStatus.Identical, second.Status);
        var reopened = new VpkConflictBatch(cache, 6);
        Task<ConflictContentComparison?> Hit() => reopened.CheckAsync(@"SCRIPTS\A.TXT", mods, true, default);
        Assert.Equal(0, (await Hit())!.HashBytes);
        Assert.Null(await reopened.CheckAsync("scripts/a.txt", mods.Reverse().ToArray(), true, default));
        string path = mods[0].Path!;
        var stamp = File.GetLastWriteTimeUtc(path);
        File.SetLastWriteTimeUtc(path, stamp.AddSeconds(-10));
        Assert.Null(await Hit());
        File.AppendAllText(path, "x");
        File.SetLastWriteTimeUtc(path, stamp);
        Assert.Null(await Hit());
    }

    [Fact]
    public void CacheEvictsOldestWithoutEvictingUpdatedKeys()
    {
        var cache = new VpkConflictComparisonCache();
        var result = new ConflictContentComparison(ConflictContentComparisonStatus.Identical, []);
        for (int i = 0; i <= 1000; i++)
        {
            var key = VpkConflictComparisonCache.Key($"scripts/{i}.txt", [])!;
            cache.Store(key, result);
            cache.Store(key, result);
        }
        Assert.False(cache.ContainsFile("scripts/0.txt"));
        Assert.True(cache.ContainsFile("scripts/1.txt"));
        Assert.True(cache.ContainsFile("scripts/1000.txt"));
    }

    [Fact]
    public async Task CancelRetainsProgressAndHydratesBeforeFiltering()
    {
        await using var root = new AddonRoot
        {
            DirectoryPath = _temp.Path, TaskScheduler = TaskScheduler.Default,
            HttpClient = new HttpClient(new StubHttpMessageHandler()), DownloadService = new FakeDownloadService()
        };
        using var block = root.BlockAutoCheck();
        var a = AddonNode.Create<LocalVpkAddon>(root);
        var b = AddonNode.Create<LocalVpkAddon>(root);
        a.Name = "first";
        b.Name = "second";
        Assert.NotEqual(a.VpkFilePath, b.VpkFilePath);
        Write(a.VpkFilePath!, "same", "different");
        Write(b.VpkFilePath!, "same", "other");
        var scan = await root.CheckVpkAddonConflictsAsync();
        FileModel[] Files() => new[] { "scripts/a.txt", "scripts/b.cfg", "scripts/missing.txt" }
            .Select(file => new FileModel(file, root, [a, b], scan, () => { })).ToArray();
        var batch = new BatchModel(() => { });
        var files = Files();
        await batch.ResetAsync(files);
        batch.ProgressChanged += () =>
        {
            if (batch.Progress == string.Format(Texts.ConflictBatchProgress, 1, 3))
                batch.Cancel();
        };
        await batch.CheckAllAsync();
        Assert.False(batch.Running);
        Assert.Equal(string.Format(Texts.ConflictBatchSummary, 1, 0, 0), batch.Summary);
        Assert.Null(files[1].Status);
        var next = new BatchModel(() => { });
        files = Files();
        await next.ResetAsync(files);
        Assert.Equal(batch.Summary, next.Summary);
        await next.CheckAllAsync();
        Assert.Equal(string.Format(Texts.ConflictBatchProgress, 3, 3), next.Progress);
        Assert.Equal(string.Format(Texts.ConflictBatchSummary, 1, 1, 1), next.Summary);
        foreach (var (filter, index) in new[] { (1, 1), (2, 0), (3, 2) })
        {
            next.Filter = filter;
            Assert.Same(files[index], Assert.Single(files, f => f.Visible));
        }
        next.Filter = 0;
        Assert.All(files, f => Assert.True(f.Visible));
    }

    [Fact]
    public async Task TextAlignmentAndFirstDifferentPair()
    {
        var a = Create("a", "first\nold\nend", "a\nb\nc");
        var b = Create("b", "first\nold\nend", "a\nc");
        var c = Create("c", "first\nnew\nend\nextra", "a\nc");
        var diff = (await VpkConflictTextDiff.LoadAsync("scripts/a.txt", [a, b, c], default)).Diff;
        Assert.Equal("c", diff!.RightName);
        Assert.Equal(ConflictLineKind.Same, diff.Lines[0].Left.Kind);
        Assert.True(diff.Lines[1].Right.Changed);
        Assert.True(diff.Lines[3].Left.Empty);
        Assert.True(diff.Lines[3].Right.Added);
        Assert.Equal(4, diff.Lines[3].Right.Number);
        var cfg = (await VpkConflictTextDiff.LoadAsync("scripts/b.cfg", [a, b], default)).Diff;
        Assert.True(cfg!.Lines[1].Left.Removed);
        Assert.True(cfg.Lines[1].Right.Empty);
        Assert.Equal(2, cfg.Lines[2].Right.Number);
        var same = (await VpkConflictTextDiff.LoadAsync("scripts/a.txt", [a, b], default)).Diff;
        Assert.All(same!.Lines, line => Assert.Equal(ConflictLineKind.Same, line.Left.Kind));
        var identical = await VpkConflictTextDiff.LoadAsync("scripts/a.txt", [a, b, a], default);
        Assert.Equal(1, identical.RightIndex);
        Assert.Equal("b", identical.Diff!.RightName);
    }

    [Fact]
    public async Task TextFailuresHaveDistinctReasons()
    {
        var valid = Create("first", "valid", "");
        async Task Check(ConflictParticipant other, ConflictTextDiffError expected)
        {
            var result = await VpkConflictTextDiff.LoadAsync("scripts/a.txt", [valid, other], default);
            Assert.Null(result.Diff);
            Assert.Equal(expected, result.Error);
        }
        await Check(Create("large", new string('a', 262145), ""), ConflictTextDiffError.FileTooLarge);
        await Check(Create("lines", new string('\n', 5001), ""), ConflictTextDiffError.TooManyLines);
        await Check(Create("binary", "a\0b", ""), ConflictTextDiffError.UnsupportedEncoding);
        await Check(valid with { Path = Path.Join(_temp.Path, "missing.vpk") }, ConflictTextDiffError.ReadFailed);
    }

    [Fact]
    public async Task SelectorsSwitchEitherSideAndAllowSameMod()
    {
        await using var root = new AddonRoot
        {
            DirectoryPath = _temp.Path, TaskScheduler = TaskScheduler.Default,
            HttpClient = new HttpClient(new StubHttpMessageHandler()), DownloadService = new FakeDownloadService()
        };
        using var block = root.BlockAutoCheck();
        var addons = new List<VpkAddon>();
        foreach (string name in new[] { "first", "second", "third" })
        {
            var addon = AddonNode.Create<LocalVpkAddon>(root);
            addon.Name = name;
            Write(addon.VpkFilePath!, name == "third" ? "changed" : "original", "");
            addons.Add(addon);
        }
        var scan = await root.CheckVpkAddonConflictsAsync();
        using var model = new FileModel("scripts/a.txt", root, [.. addons], scan, () => { });
        async Task WaitForPair(string left, string right)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (model.Diff?.LeftName != left || model.Diff?.RightName != right)
                await Task.Delay(5, timeout.Token);
        }
        model.Expanded = true;
        await WaitForPair("first", "third");
        Assert.True(model.ShowSelectors);
        Assert.Equal(2, model.RightIndex);
        model.RightIndex = 1;
        model.LeftIndex = 2;
        await WaitForPair("third", "second");
        Assert.True(model.Diff!.Lines[0].Left.Changed);
        model.RightIndex = 2;
        await WaitForPair("third", "third");
        Assert.Equal(ConflictLineKind.Same, model.Diff!.Lines[0].Right.Kind);
        model.Expanded = false;
        Assert.Null(model.Diff);
        using var pair = new FileModel("scripts/a.txt", root, [.. addons.Take(2)], scan, () => { });
        pair.Expanded = true;
        Assert.False(pair.ShowSelectors);
    }

    [Fact]
    public void StrictTextLimitsAndEncoding()
    {
        foreach (var encoding in new[] { Encoding.Unicode, Encoding.BigEndianUnicode, Encoding.UTF8 })
            Assert.Equal("文本", Assert.Single(VpkConflictTextDiff.Decode([.. encoding.GetPreamble(), .. encoding.GetBytes("文本")]).Lines));
        Assert.Equal(ConflictTextDiffError.UnsupportedEncoding, VpkConflictTextDiff.Decode([0xc0, 0xaf]).Error);
        Assert.Equal(ConflictTextDiffError.UnsupportedEncoding, VpkConflictTextDiff.Decode([0xff, 0xfe, 0x61]).Error);
        Assert.Equal(ConflictTextDiffError.UnsupportedEncoding, VpkConflictTextDiff.Decode([0x61, 0x01]).Error);
        Assert.Equal(ConflictTextDiffError.FileTooLarge, VpkConflictTextDiff.Decode(new byte[262145]).Error);
        Assert.Equal(5000, VpkConflictTextDiff.Decode(Encoding.UTF8.GetBytes(new string('\n', 5000))).Lines.Length);
        Assert.Equal(ConflictTextDiffError.TooManyLines, VpkConflictTextDiff.Decode(Encoding.UTF8.GetBytes(new string('\n', 5001))).Error);
    }
}
