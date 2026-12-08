using SteamDatabase.ValvePak;
using Xunit;

namespace FireAxe.Core.Tests;

public class ConflictScanApplyTests
{
    private static AddonRoot CreateRoot(string dir) => new()
    {
        TaskScheduler = TaskScheduler.Default,
        HttpClient = new HttpClient(new StubHttpMessageHandler()),
        DownloadService = new FakeDownloadService(),
        DirectoryPath = dir,
    };

    private static void WriteVpk(string path, string entryPath, int payloadLength)
    {
        using var pak = new Package();
        pak.AddFile(entryPath, new byte[payloadLength]);
        pak.Write(path);
    }

    private static (LocalVpkAddon A, LocalVpkAddon B) CreateConflictingPair(AddonRoot root)
    {
        var a = AddonNode.Create<LocalVpkAddon>(root);
        a.Name = "a";
        a.IsEnabled = true;
        var b = AddonNode.Create<LocalVpkAddon>(root);
        b.Name = "b";
        b.IsEnabled = true;
        WriteVpk(a.VpkFilePath!, "scripts/shared.txt", 16);
        WriteVpk(b.VpkFilePath!, "scripts/shared.txt", 16);
        return (a, b);
    }

    [Fact]
    public async Task Snapshot_Then_Scan_IsPureAndFrozen()
    {
        using var temp = new TempDirectory();
        var root = CreateRoot(temp.Path);
        using (root.BlockAutoCheck())
        {
            var (a, b) = CreateConflictingPair(root);

            var snapshot = AddonConflictUtils.CreateSnapshot(root.Nodes);
            Assert.Equal(2, snapshot.Items.Count);
            Assert.Contains(snapshot.Items, item => item.Addon == a && item.VpkPath == a.VpkFilePath);
            Assert.Contains(snapshot.Items, item => item.Addon == b && item.VpkPath == b.VpkFilePath);

            // Mutating the live tree after the snapshot must not change the
            // scan outcome: the scan only reads snapshot values.
            b.IsEnabled = false;

            var result = await AddonConflictUtils.ScanConflictsAsync(snapshot);
            Assert.True(result.HasConflict);
            Assert.Contains("scripts/shared.txt", result.ConflictingFiles);
            Assert.Contains(a, result.ConflictingAddons);
            Assert.Contains(b, result.ConflictingAddons);
        }
        await root.DisposeAsync();
    }

    [Fact]
    public async Task RootCheck_AppliesThenClearsConflictProblem()
    {
        using var temp = new TempDirectory();
        var root = CreateRoot(temp.Path);
        using (root.BlockAutoCheck())
        {
            var (a, b) = CreateConflictingPair(root);

            var first = await root.CheckVpkAddonConflictsAsync();
            Assert.True(first.HasConflict);
            Assert.Contains(a.Problems, problem => problem is VpkAddonConflictProblem);
            Assert.Contains(b.Problems, problem => problem is VpkAddonConflictProblem);
            Assert.NotEmpty(a.ConflictingFilesWithAddonIds);
            Assert.NotEmpty(a.ConflictingAddonIdsWithFiles);

            // Wait for the dedupe slot to clear before starting a new check.
            for (int i = 0; i < 100 && root.CheckVpkAddonConflictsTask is not null; i++)
            {
                await Task.Delay(10);
            }
            Assert.Null(root.CheckVpkAddonConflictsTask);

            // Remove the conflict (different length busts the file-list
            // cache); the apply phase must invalidate the stale problem and
            // conflict collections.
            WriteVpk(b.VpkFilePath!, "scripts/other.txt", 64);
            var second = await root.CheckVpkAddonConflictsAsync();
            Assert.False(second.HasConflict);
            Assert.DoesNotContain(a.Problems, problem => problem is VpkAddonConflictProblem);
            Assert.DoesNotContain(b.Problems, problem => problem is VpkAddonConflictProblem);
            Assert.Empty(a.ConflictingFilesWithAddonIds);
            Assert.Empty(a.ConflictingAddonIdsWithFiles);
            Assert.Empty(b.ConflictingFilesWithAddonIds);
            Assert.Empty(b.ConflictingAddonIdsWithFiles);
        }
        await root.DisposeAsync();
    }
}
