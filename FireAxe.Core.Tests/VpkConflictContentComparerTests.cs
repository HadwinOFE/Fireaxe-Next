extern alias Gui;

using SteamDatabase.ValvePak;
using Xunit;
using FileModel = Gui::FireAxe.AwAUIApp.Services.ConflictFile;
using Status = FireAxe.ConflictContentComparisonStatus;

namespace FireAxe.Core.Tests;

public sealed class VpkConflictContentComparerTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private const string Target = "scripts/shared.txt";

    public void Dispose() => _dir.Dispose();

    private string Write(byte[] bytes, int preload = 0, bool shard = false, uint? length = null,
        bool corrupt = false, bool duplicate = false)
    {
        var prefix = Path.Join(_dir.Path, Guid.NewGuid().ToString());
        var path = prefix + "_dir.vpk";
        using var package = new Package();
        package.AddFile(Target, bytes);
        var crc = package.FindEntry(Target)!.CRC32;
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);
        writer.Write(0x55aa1234);
        writer.Write(1);
        writer.Write(0);
        writer.Write("txt\0scripts\0"u8);
        for (int i = 0; i < (duplicate ? 2 : 1); i++)
        {
            writer.Write("shared\0"u8);
            writer.Write(crc);
            writer.Write((ushort)preload);
            writer.Write((ushort)(shard ? 0 : 0x7fff));
            writer.Write(0);
            writer.Write(length ?? (uint)(bytes.Length - preload));
            writer.Write(ushort.MaxValue);
            writer.Write(bytes, 0, preload);
        }
        writer.Write("\0\0\0"u8);
        var end = stream.Position;
        stream.Position = 8;
        writer.Write((int)end - 12);
        stream.Position = end;
        var body = bytes[preload..];
        if (corrupt) body[0] ^= 1;
        if (!shard) writer.Write(body);
        else if (body.Length > 0) File.WriteAllBytes(prefix + "_000.vpk", body);
        return path;
    }

    private static Task<ConflictContentComparison> Compare(params string[] paths) =>
        VpkConflictContentComparer.CompareAsync(Target, paths.Select(p => new ConflictParticipant(Guid.NewGuid(), p, true, 1, p)));

    [Fact]
    public async Task PreloadMixedShardAndGrouping()
    {
        byte[] bytes = [1, 2, 3];
        var first = Write(bytes, 3, true);
        var result = await Compare(first, Write(bytes, 1), Write(bytes, 1, true), Write([4]));
        Assert.Equal(Status.Different, result.Status);
        Assert.Equal(new int?[] { 1, 1, 1, 2 }, result.Entries.Select(e => e.Group));
        Assert.False(VpkArchiveCache.TryGetCachedFiles(first, out _));
        Assert.Equal(Status.Identical, (await Compare(Write([]), Write([]))).Status);
    }

    [Fact]
    public async Task CollisionRequiresSha256()
    {
        var a = Write("plumless"u8.ToArray());
        var b = Write("buckeroo"u8.ToArray());
        Assert.Equal(BitConverter.ToUInt32(File.ReadAllBytes(a), 31), BitConverter.ToUInt32(File.ReadAllBytes(b), 31));
        Assert.Equal(Status.Different, (await Compare(a, b)).Status);
    }

    [Fact]
    public async Task PerEntryFailuresAndOverflow()
    {
        var oversized = Write([1]);
        using (var stream = File.OpenWrite(oversized))
        {
            stream.Position = 8;
            stream.Write(BitConverter.GetBytes(32 * 1024 * 1024 + 1));
        }
        var result = await Compare(Write([1]), Write([1], corrupt: true), Write([], shard: true, length: 1),
            Write([1], 1, length: uint.MaxValue), Write([1], duplicate: true), oversized, "missing.vpk");
        Assert.Equal(Status.Unreadable, result.Status);
        Assert.Equal(new ConflictReadError?[] { null, ConflictReadError.Crc, ConflictReadError.MissingShard,
            ConflictReadError.Truncated, ConflictReadError.Ambiguous, ConflictReadError.DirectoryTooLarge,
            ConflictReadError.MissingFile }, result.Entries.Select(e => e.Error));
    }

    [Fact]
    public async Task LargeEntriesUseMetadata()
    {
        const int size = 32 * 1024 * 1024 + 1;
        var path = Write([], length: size);
        using (var stream = File.OpenWrite(path)) stream.SetLength(stream.Length + size);
        var result = await Compare(path, path);
        Assert.Equal(Status.Identical, result.Status);
        Assert.All(result.Entries, e => Assert.True(e.MetadataOnly));
    }

    [Fact]
    public async Task BudgetSkipsOnlyRemainingEntries()
    {
        var path = Write([1, 2]);
        var participants = Enumerable.Range(0, 3).Select(i => new ConflictParticipant(Guid.NewGuid(), i.ToString(), true, 1, path));
        var result = await VpkConflictContentComparer.CompareAsync(Target, participants, 4, default);
        Assert.Equal(Status.Identical, result.Status);
        Assert.Equal(new[] { false, false, true }, result.Entries.Select(e => e.MetadataOnly));
    }

    [Fact]
    public async Task CancellationAndFrozenInputs()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            VpkConflictContentComparer.CompareAsync(Target, [], new CancellationToken(true)));
        var path = Write([1]);
        var input = new List<ConflictParticipant> { new(Guid.NewGuid(), "a", true, 1, path), new(Guid.NewGuid(), "b", true, 1, path) };
        var task = VpkConflictContentComparer.CompareAsync(Target, input);
        input.Clear();
        Assert.Equal(Status.Identical, (await task).Status);
    }

    [Fact]
    public async Task DetailsIncludeCurrentAndKeepWarnings()
    {
        await using var root = new AddonRoot
        {
            TaskScheduler = TaskScheduler.Default, HttpClient = new HttpClient(new StubHttpMessageHandler()),
            DownloadService = new FakeDownloadService(), DirectoryPath = _dir.Path
        };
        using var block = root.BlockAutoCheck();
        var a = AddonNode.Create<LocalVpkAddon>(root);
        var b = AddonNode.Create<LocalVpkAddon>(root);
        a.Name = "a";
        b.Name = "b";
        a.IsEnabled = b.IsEnabled = true;
        File.Copy(Write([1]), a.VpkFilePath!);
        File.Copy(Write([1]), b.VpkFilePath!);
        var scan = await root.CheckVpkAddonConflictsAsync();
        using var vm = new FileModel(Target, root, [a, b], scan, () => { });
        await vm.CheckAsync(new VpkConflictBatch(), false, default);
        Assert.Empty(vm.Details);
        Assert.Equal(Gui::FireAxe.Resources.Texts.ConflictCompareIdentical, vm.Verdict);
        Assert.Contains(a.Problems, p => p is VpkAddonConflictProblem);
        File.WriteAllBytes(b.VpkFilePath!, []);
        await vm.CheckAsync(new VpkConflictBatch(), false, default);
        Assert.Single(vm.Details);
        Assert.Contains(a.Problems, p => p is VpkAddonConflictProblem);
        FileModel? stale = null;
        using var pending = stale = new FileModel(Target, root, [a, b], scan, () =>
        {
            if (stale?.Busy == true) stale.Dispose();
        });
        await stale.CheckAsync(new VpkConflictBatch(), false, default);
        Assert.Null(stale.Verdict);
    }
}
