extern alias Gui;

using System.Text;
using SteamDatabase.ValvePak;
using Xunit;
using FileModel = Gui::FireAxe.ViewModels.ConflictingVpkFileWithAddonsViewModel;
using BatchModel = Gui::FireAxe.ViewModels.ConflictBatchViewModel;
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
        FileModel[] Files() => new[] { "scripts/a.txt", "scripts/b.cfg", "scripts/missing.txt" }
            .Select(file => new FileModel(file, root, [a.Id, b.Id])).ToArray();
        var batch = new BatchModel();
        var files = Files();
        await batch.ResetAsync(files);
        batch.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(batch.Progress) && batch.Progress == string.Format(Texts.ConflictBatchProgress, 1, 3))
                batch.Cancel();
        };
        await batch.CheckAllAsync();
        Assert.False(batch.Running);
        Assert.Equal(string.Format(Texts.ConflictBatchSummary, 1, 0, 0), batch.Summary);
        Assert.Null(files[1].Status);
        var next = new BatchModel();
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
        var diff = await VpkConflictTextDiff.LoadAsync("scripts/a.txt", [a, b, c], default);
        Assert.Equal("c", diff!.RightName);
        Assert.Equal(ConflictLineKind.Same, diff.Lines[0].Left.Kind);
        Assert.True(diff.Lines[1].Right.Changed);
        Assert.True(diff.Lines[3].Left.Empty);
        Assert.True(diff.Lines[3].Right.Added);
        Assert.Equal(4, diff.Lines[3].Right.Number);
        var cfg = await VpkConflictTextDiff.LoadAsync("scripts/b.cfg", [a, b], default);
        Assert.True(cfg!.Lines[1].Left.Removed);
        Assert.True(cfg.Lines[1].Right.Empty);
        Assert.Equal(2, cfg.Lines[2].Right.Number);
        var same = await VpkConflictTextDiff.LoadAsync("scripts/a.txt", [a, b], default);
        Assert.All(same!.Lines, line => Assert.Equal(ConflictLineKind.Same, line.Left.Kind));
        Assert.Null(await VpkConflictTextDiff.LoadAsync("scripts/a.txt", [a, Create("large", new string('a', 262145), "")], default));
        Assert.Null(await VpkConflictTextDiff.LoadAsync("scripts/a.txt", [a, Create("binary", "a\0b", "")], default));
    }

    [Fact]
    public void StrictTextLimitsAndEncoding()
    {
        foreach (var encoding in new[] { Encoding.Unicode, Encoding.BigEndianUnicode, Encoding.UTF8 })
            Assert.Equal("文本", Assert.Single(VpkConflictTextDiff.Decode([.. encoding.GetPreamble(), .. encoding.GetBytes("文本")])));
        Assert.Throws<DecoderFallbackException>(() => VpkConflictTextDiff.Decode([0xc0, 0xaf]));
        Assert.Throws<InvalidDataException>(() => VpkConflictTextDiff.Decode([0x61, 0x01]));
        Assert.Throws<InvalidDataException>(() => VpkConflictTextDiff.Decode(new byte[262145]));
        Assert.Equal(5000, VpkConflictTextDiff.Decode(Encoding.UTF8.GetBytes(new string('\n', 5000))).Length);
        Assert.Throws<InvalidDataException>(() => VpkConflictTextDiff.Decode(Encoding.UTF8.GetBytes(new string('\n', 5001))));
    }
}
