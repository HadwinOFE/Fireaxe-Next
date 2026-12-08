using Xunit;

namespace FireAxe.Core.Tests;

// B1: Import scan/apply split. Scan is pure data (creates no groups);
// ApplyImport replays the plan, creating groups/nodes and moving files.
public class ImportScanApplyTests
{
    private static AddonRoot CreateRoot(string dir) => new()
    {
        TaskScheduler = TaskScheduler.Default,
        HttpClient = new HttpClient(new StubHttpMessageHandler()),
        DownloadService = new FakeDownloadService(),
        DirectoryPath = dir,
    };

    private static async Task WriteFileAsync(string path, int size = 4)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, new byte[size]);
    }

    private static async Task WriteWorkshopAsync(string dirPath, ulong publishedFileId)
    {
        Directory.CreateDirectory(dirPath);
        await File.WriteAllTextAsync(
            Path.Join(dirPath, WorkshopVpkAddon.MetaInfoFileName),
            $$"""{"PublishedFileId":{{publishedFileId}},"TimeUpdated":1,"CurrentFile":"mod.vpk"}""");
        await WriteFileAsync(Path.Join(dirPath, "mod.vpk"));
    }

    [Fact]
    public async Task Scan_CreatesNoGroups_ApplyImportsLocalAndWorkshop()
    {
        using var temp = new TempDirectory();
        var root = CreateRoot(temp.Path);
        using (root.BlockAutoCheck())
        {
            await WriteFileAsync(Path.Join(temp.Path, "Top.vpk"));
            await WriteFileAsync(Path.Join(temp.Path, "GroupA", "Nested", "Deep.vpk"));
            await WriteWorkshopAsync(Path.Join(temp.Path, "GroupA", "Mod.workshop"), 12345);
            await WriteFileAsync(Path.Join(temp.Path, "GroupA", "ignore.txt"));
            Directory.CreateDirectory(Path.Join(temp.Path, "EmptyDir"));

            // A known node already in the tree must not be re-imported.
            var existing = AddonNode.Create<LocalVpkAddon>(root);
            existing.Name = "Existing";
            await WriteFileAsync(existing.FullFilePath);

            var plan = ImportScanner.Scan(ImportScanner.CreateSnapshot(root, null));

            // Scan is pure data: no groups (or anything else) were created.
            Assert.Single(root.Nodes);
            Assert.Equal(3, plan.Items.Count);
            Assert.Contains(plan.Items, item =>
                item.Kind == ImportPlanItemKind.Local
                && item.GroupRelativePath == ""
                && Path.GetFileName(item.SourcePath) == "Top.vpk");
            Assert.Contains(plan.Items, item =>
                item.Kind == ImportPlanItemKind.Local
                && item.GroupRelativePath == Path.Join("GroupA", "Nested")
                && Path.GetFileName(item.SourcePath) == "Deep.vpk");
            Assert.Contains(plan.Items, item =>
                item.Kind == ImportPlanItemKind.Workshop
                && item.GroupRelativePath == "GroupA"
                && item.PublishedFileId == 12345UL);

            var result = root.ApplyImport(plan);

            Assert.Equal(3, result.SuccessCount);
            Assert.Equal(0, result.FailureCount);

            var groupA = Assert.IsType<AddonGroup>(
                Assert.Single(root.Nodes, node => node.Name == "GroupA"));
            // Empty directories do not become groups.
            Assert.DoesNotContain(root.Nodes, node => node.Name == "EmptyDir");

            var nested = Assert.IsType<AddonGroup>(
                Assert.Single(groupA.Children, node => node.Name == "Nested"));
            var deep = Assert.IsType<LocalVpkAddon>(
                Assert.Single(nested.Children, node => node.Name == "Deep"));
            Assert.True(File.Exists(deep.FullFilePath));

            var workshop = Assert.IsType<WorkshopVpkAddon>(
                Assert.Single(groupA.Children, node => node.Name == "Mod"));
            Assert.Equal(12345UL, workshop.PublishedFileId);
            Assert.True(Directory.Exists(workshop.FullFilePath));

            var top = Assert.IsType<LocalVpkAddon>(
                Assert.Single(root.Nodes, node => node.Name == "Top"));
            Assert.True(File.Exists(top.FullFilePath));
        }
        await root.DisposeAsync();
    }

    [Fact]
    public async Task ImportAsync_IntoExistingGroup_SkipsKnownAndImportsNew()
    {
        using var temp = new TempDirectory();
        var root = CreateRoot(temp.Path);
        using (root.BlockAutoCheck())
        {
            var group = AddonNode.Create<AddonGroup>(root);
            group.Name = "Base";
            Directory.CreateDirectory(group.FullFilePath);

            var known = AddonNode.Create<LocalVpkAddon>(root, group);
            known.Name = "Known";
            await WriteFileAsync(known.FullFilePath);
            await WriteFileAsync(Path.Join(group.FullFilePath, "Sub", "New.vpk"));

            var result = await root.ImportAsync(group);

            Assert.Equal(1, result.SuccessCount);
            Assert.Equal(0, result.FailureCount);
            var sub = Assert.IsType<AddonGroup>(
                Assert.Single(group.Children, node => node.Name == "Sub"));
            var imported = Assert.IsType<LocalVpkAddon>(
                Assert.Single(sub.Children, node => node.Name == "New"));
            Assert.True(File.Exists(imported.FullFilePath));
            // The known node was not duplicated.
            Assert.Single(group.Children, node => node.Name == "Known");
        }
        await root.DisposeAsync();
    }

    [Fact]
    public async Task ImportAsync_SameNameWorkshopAndLocal_RenamesAndMoves()
    {
        using var temp = new TempDirectory();
        var root = CreateRoot(temp.Path);
        using (root.BlockAutoCheck())
        {
            // Mod.workshop and Mod.vpk both want the node name "Mod" in
            // GroupA; the second one applied must be renamed and its file
            // moved to match, as the old interleaved import did.
            await WriteWorkshopAsync(Path.Join(temp.Path, "GroupA", "Mod.workshop"), 6789);
            await WriteFileAsync(Path.Join(temp.Path, "GroupA", "Mod.vpk"));

            var result = await root.ImportAsync();

            Assert.Equal(2, result.SuccessCount);
            Assert.Equal(0, result.FailureCount);
            var groupA = Assert.IsType<AddonGroup>(
                Assert.Single(root.Nodes, node => node.Name == "GroupA"));
            Assert.Equal(2, groupA.Children.Count);
            Assert.NotEqual(groupA.Children[0].Name, groupA.Children[1].Name);
            foreach (var node in groupA.Children)
            {
                Assert.True(
                    File.Exists(node.FullFilePath) || Directory.Exists(node.FullFilePath),
                    $"Missing imported file for {node.Name}: {node.FullFilePath}");
            }
        }
        await root.DisposeAsync();
    }
}
