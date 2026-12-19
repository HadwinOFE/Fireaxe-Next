using System.IO.Compression;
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

    private static string CreateZip(string directory, string name, params string[] entries)
    {
        string path = Path.Join(directory, name);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (string entry in entries)
        {
            using var stream = archive.CreateEntry(entry).Open();
            stream.WriteByte(42);
        }
        return path;
    }

    [Theory]
    [InlineData(".vpk")]
    [InlineData(".VPK")]
    [InlineData(".Vpk")]
    [InlineData(".vPk")]
    public async Task VpkExtension_AllEntryPointsRegisterOnce(string extension)
    {
        using var source = new TempDirectory();
        using var library = new TempDirectory();
        await using var root = CreateRoot(library.Path);
        using var block = root.BlockAutoCheck();
        var imports = new AddonImportQueue(root);
        string direct = Path.Join(source.Path, "direct" + extension);
        await WriteFileAsync(direct);
        Assert.True(AddonImportQueue.IsSupportedFile(direct));
        Assert.False(AddonImportQueue.IsSupportedFile(direct + ".txt"));
        string zip = CreateZip(source.Path, "mods.ZIP", "wrapper/packed" + extension, "wrapper/readme");

        await WriteFileAsync(Path.Join(library.Path, "manual" + extension));
        var drop = await imports.DropAsync(null, [direct, zip]);
        Assert.Equal(2, drop!.Import!.SuccessCount);
        Assert.Null(root.TryGetNodeByName("manual"));
        Assert.IsType<LocalVpkAddon>(root.TryGetNodeByName("direct"));
        Assert.IsType<LocalVpkAddon>(root.TryGetNodeByPath("mods/packed"));

        var scan = await imports.ScanAsync();
        Assert.Equal("manual", Assert.Single(scan!.Items).Addon.Name);
        Assert.All(root.GetDescendants().OfType<LocalVpkAddon>(), node => Assert.True(File.Exists(node.FullFilePath)));
        Assert.Empty((await root.ImportAsync()).Items);
        Assert.Empty((await imports.ScanAsync())!.Items);
    }

    [Fact]
    public async Task Drop_MixedFailuresDuplicatesAndMissingNode_OnlyRegistersNewFiles()
    {
        using var source = new TempDirectory();
        using var library = new TempDirectory();
        await using var root = CreateRoot(library.Path);
        using var block = root.BlockAutoCheck();
        var imports = new AddonImportQueue(root);
        var known = AddonNode.Create<LocalVpkAddon>(root);
        known.Name = "restore";
        string[] paths = new[] { "first.vpk", "blocked.vpk", "restore.vpk", "last.vpk", "bad.zip", "note.txt" }
            .Select(name => Path.Join(source.Path, name)).ToArray();
        foreach (string path in paths) await WriteFileAsync(path);
        Directory.CreateDirectory(Path.Join(library.Path, "blocked.vpk"));
        var result = await imports.DropAsync(null, [.. paths, paths[0]]);
        Assert.Equal(["first.vpk", "last.vpk"], result!.Import!.Items.Select(item => item.RelativeFilePath));
        Assert.Equal(["blocked.vpk"], result.FailedFileNames);
        Assert.Equal(["first.vpk"], result.SkippedFileNames);
        Assert.Equal(["bad.zip"], result.FailedArchiveNames);
        Assert.Equal(1, result.IgnoredFileCount);
        Assert.True(File.Exists(known.FullFilePath));
        Assert.Same(known, root.TryGetNodeByName("restore"));
        Assert.Equal(3, root.Nodes.Count);
        Assert.Empty(Directory.EnumerateFiles(library.Path, "*.copying"));
        await WriteFileAsync(paths[0], 16);
        var repeated = await imports.DropAsync(null, [paths[0]]);
        Assert.Null(repeated!.Import);
        Assert.Equal(4, new FileInfo(Path.Join(library.Path, "first.vpk")).Length);
        Assert.Empty((await imports.ScanAsync())!.Items);
    }

    [Fact]
    public async Task Drop_SharedArchiveAndAddonName_ReservesFolderBeforeNamingAddon()
    {
        using var source = new TempDirectory();
        using var library = new TempDirectory();
        await using var root = CreateRoot(library.Path);
        using var block = root.BlockAutoCheck();
        string zip = CreateZip(source.Path, "pack.zip", "inside.vpk");
        string file = Path.Join(source.Path, "pack.vpk");
        await WriteFileAsync(file);
        var imports = new AddonImportQueue(root);
        var drop = await imports.DropAsync(null, [file, zip]);
        Assert.Equal(2, drop!.Import!.SuccessCount);
        Assert.IsType<LocalVpkAddon>(root.TryGetNodeByPath("pack/inside"));
        var renamed = Assert.IsType<LocalVpkAddon>(root.TryGetNodeByName("pack(1)"));
        Assert.True(File.Exists(renamed.FullFilePath));
        Assert.Empty((await imports.ScanAsync())!.Items);
    }

    [Fact]
    public async Task Scan_GroupNameConflict_DoesNotPreventOtherRegistrations()
    {
        using var library = new TempDirectory();
        await using var root = CreateRoot(library.Path);
        using var block = root.BlockAutoCheck();
        var known = AddonNode.Create<LocalVpkAddon>(root);
        known.Name = "Taken";
        await WriteFileAsync(known.FullFilePath);
        await WriteFileAsync(Path.Join(library.Path, "Taken", "one.vpk"));
        await WriteFileAsync(Path.Join(library.Path, "OK", "two.vpk"));
        var imports = new AddonImportQueue(root);
        var result = await imports.ScanAsync();
        Assert.Equal(1, result!.FailureCount);
        Assert.Equal(1, result.SuccessCount);
        Assert.Same(known, root.TryGetNodeByName("Taken"));
        Assert.IsType<LocalVpkAddon>(root.TryGetNodeByPath("OK/two"));
        Assert.Equal(2, root.Nodes.Count);
    }

    [Fact]
    public async Task Drop_ArchiveDirectoryCreationFailureAndDuplicate_KeepSurroundingSuccesses()
    {
        using var source = new TempDirectory();
        using var library = new TempDirectory();
        await using var root = CreateRoot(library.Path);
        using var block = root.BlockAutoCheck();
        string zip = CreateZip(source.Path, "pack.zip", "one.vpk", "blocked/file.vpk", "one.vpk", "sub/two.vpk");
        await WriteFileAsync(Path.Join(library.Path, "pack", "blocked"));

        var drop = await new AddonImportQueue(root).DropAsync(null, [zip]);
        Assert.Equal(2, drop!.Import!.SuccessCount);
        Assert.Equal([Path.Join("pack", "blocked", "file.vpk")], drop.FailedFileNames);
        Assert.Equal([Path.Join("pack", "one.vpk")], drop.SkippedFileNames);
        Assert.IsType<LocalVpkAddon>(root.TryGetNodeByPath("pack/one"));
        Assert.IsType<LocalVpkAddon>(root.TryGetNodeByPath("pack/sub/two"));
        Assert.Equal(2, root.GetDescendants().OfType<LocalVpkAddon>().Count());
    }

    [Fact]
    public async Task Drop_ArchiveAbortsAfterFirstMove_RegistersLandedItem()
    {
        using var source = new TempDirectory();
        using var library = new TempDirectory();
        await using var root = CreateRoot(library.Path);
        using var block = root.BlockAutoCheck();
        string zip = CreateZip(source.Path, "pack.zip", "one.vpk", "two.vpk");
        var drop = await new AddonImportQueue(root).DropAsync(null, [zip], (_, _, _, done, _) =>
        {
            if (done == 1) throw new IOException("Interrupted archive");
        });
        Assert.Equal(["pack.zip"], drop!.FailedArchiveNames);
        Assert.Equal(1, drop.Import!.SuccessCount);
        Assert.IsType<LocalVpkAddon>(root.TryGetNodeByPath("pack/one"));
        Assert.Null(root.TryGetNodeByPath("pack/two"));
    }

    [Fact]
    public async Task Drop_StaleGroupFromAnotherLibrary_RejectsBeforeCopyAndQueueRemainsUsable()
    {
        using var source = new TempDirectory();
        using var libraryA = new TempDirectory();
        using var libraryB = new TempDirectory();
        await using var a = CreateRoot(libraryA.Path);
        await using var b = CreateRoot(libraryB.Path);
        using var blockA = a.BlockAutoCheck();
        using var blockB = b.BlockAutoCheck();
        var groupA = AddonNode.Create<AddonGroup>(a);
        groupA.Name = "Original";
        var importsB = new AddonImportQueue(b);
        string file = Path.Join(source.Path, "addon.vpk");
        await WriteFileAsync(file);

        await Assert.ThrowsAsync<InvalidOperationException>(() => importsB.DropAsync(groupA, [file]));
        Assert.Empty(Directory.EnumerateFiles(libraryA.Path, "*", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateFiles(libraryB.Path, "*", SearchOption.AllDirectories));
        Assert.Empty(groupA.Children);
        Assert.Equal(1, (await importsB.DropAsync(null, [file]))!.Import!.SuccessCount);
        Assert.IsType<LocalVpkAddon>(Assert.Single(b.Nodes));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeaveDuringDrop_DrainsOriginalGroupAndQueuedScanBeforeSaving(bool shutdown)
    {
        using var source = new TempDirectory();
        using var libraryA = new TempDirectory();
        using var libraryB = new TempDirectory();
        await using var a = CreateRoot(libraryA.Path);
        await using var b = CreateRoot(libraryB.Path);
        using var blockA = a.BlockAutoCheck();
        using var blockB = b.BlockAutoCheck();
        a.LoadFile();
        var group = AddonNode.Create<AddonGroup>(a);
        group.Name = "Target";
        var other = AddonNode.Create<AddonGroup>(a);
        other.Name = "Other";
        var imports = new AddonImportQueue(a);
        var landed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        string zip = CreateZip(source.Path, "pack.zip", "one.vpk", "two.vpk");
        var current = group;
        var drop = imports.DropAsync(current, [zip], (_, _, _, done, _) =>
        {
            if (done != 1) return;
            landed.SetResult();
            if (!resume.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
        });
        await landed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        current = other;
        var scan = imports.ScanAsync();
        using (imports.BlockNew())
        {
            var draining = imports.DrainAsync();
            try
            {
                Assert.False(draining.IsCompleted);
                Assert.Throws<AddonNodeMoveDeniedException>(() => group.Name = "Changed");
                Assert.Null(await imports.DropAsync(current, [zip]));
                Assert.Null(await imports.ScanAsync(current));
            }
            finally
            {
                resume.Set();
            }
            await draining;
            a.Save();
        }
        Assert.Equal(2, (await drop)!.Import!.SuccessCount);
        Assert.Empty((await scan)!.Items);
        Assert.Empty(other.Children);
        Assert.False(imports.IsBlocked);
        await a.DisposeAsync();
        if (!shutdown)
        {
            b.LoadFile();
            Assert.Empty((await new AddonImportQueue(b).ScanAsync())!.Items);
            Assert.Empty(b.Nodes);
            Assert.Empty(Directory.EnumerateFiles(libraryB.Path, "*.vpk", SearchOption.AllDirectories));
        }

        await using var reopened = CreateRoot(libraryA.Path);
        using var blocked = reopened.BlockAutoCheck();
        reopened.LoadFile();
        Assert.Equal(2, reopened.GetDescendants().OfType<LocalVpkAddon>().Count());
        foreach (string name in new[] { "one", "two" })
        {
            var node = Assert.IsType<LocalVpkAddon>(reopened.TryGetNodeByPath($"Target/pack/{name}"));
            Assert.True(File.Exists(node.FullFilePath));
        }
    }

    [Fact]
    public async Task DiskScansSkipDirectoryLinksIncludingLoopsAndLinkedWorkshop()
    {
        using var library = new TempDirectory();
        using var outside = new TempDirectory();
        await using var root = CreateRoot(library.Path);
        await WriteWorkshopAsync(outside.Path, 123);
        Directory.CreateDirectory(Path.Join(outside.Path, "empty"));
        string linked = Path.Join(library.Path, "external.workshop");
        Directory.CreateSymbolicLink(linked, outside.Path);
        Directory.CreateSymbolicLink(Path.Join(library.Path, "loop"), library.Path);
        string local = Path.Join(library.Path, "local.vpk");
        await WriteFileAsync(local);

        Assert.True(FileSystemUtils.IsReparsePoint(linked));
        Assert.False(FileSystemUtils.IsReparsePoint(local));
        Assert.False(FileSystemUtils.IsReparsePoint(Path.Join(library.Path, "missing")));
        var plan = ImportScanner.Scan(ImportScanner.CreateSnapshot(root, null));
        Assert.Equal(local, Assert.Single(plan.Items).SourcePath);
        Assert.Equal(local, Assert.Single(root.EnumerateUserFileSystemEntries()));
        Assert.DoesNotContain(FileSystemUtils.FindEmptyDirectories(library.Path),
            path => path.Contains("external.workshop") || path.Contains("loop"));
        Assert.Empty(FileSystemUtils.FindEmptyDirectories(linked));
        Assert.Empty(ImportScanner.Scan(new ImportScanSnapshot(linked, null, [])).Items);
    }

    [Fact]
    public async Task DiskScansStopAtDepth64WithoutDroppingSiblings()
    {
        using var library = new TempDirectory();
        await using var root = CreateRoot(library.Path);
        var depth63 = Path.Join(library.Path, Path.Join(Enumerable.Repeat("d", 63).ToArray()));
        var depth64 = Path.Join(depth63, "d");
        var depth65 = Path.Join(depth64, "d");
        var allowed = Path.Join(depth64, "ok.vpk");
        var sibling = Path.Join(library.Path, "sibling.vpk");
        await WriteFileAsync(allowed);
        await WriteFileAsync(Path.Join(depth65, "too-deep.vpk"));
        await WriteWorkshopAsync(Path.Join(depth64, "too-deep.workshop"), 31);
        await WriteFileAsync(sibling);
        string empty = Directory.CreateDirectory(Path.Join(depth63, "empty")).FullName;
        string hidden = Directory.CreateDirectory(Path.Join(depth64, "empty")).FullName;

        var plan = ImportScanner.Scan(ImportScanner.CreateSnapshot(root, null));
        Assert.Equal(2, plan.Items.Count);
        Assert.Contains(plan.Items, item => item.SourcePath == allowed);
        Assert.Contains(plan.Items, item => item.SourcePath == sibling);
        var entries = root.EnumerateUserFileSystemEntries().ToArray();
        Assert.Contains(allowed, entries);
        Assert.Contains(sibling, entries);
        Assert.DoesNotContain(entries, path => path.StartsWith(depth65, StringComparison.Ordinal));
        Assert.DoesNotContain(hidden, entries);
        var emptyDirectories = FileSystemUtils.FindEmptyDirectories(library.Path).ToArray();
        Assert.Contains(empty, emptyDirectories);
        Assert.DoesNotContain(hidden, emptyDirectories);
    }

    [Fact]
    public async Task ScanRecognizesMixedCaseWorkshopAndExcludesInternalDirectories()
    {
        using var library = new TempDirectory();
        await using var root = CreateRoot(library.Path);
        using var block = root.BlockAutoCheck();
        await WriteWorkshopAsync(Path.Join(library.Path, "Mod.WoRkShOp"), 123);
        await WriteFileAsync(Path.Join(library.Path, ".ADDONROOTDIR", "private.vpk"));
        await WriteFileAsync(Path.Join(library.Path, "group", ".AddonRootDir", "private.vpk"));
        await WriteFileAsync(Path.Join(library.Path, ".ADDONROOT"));
        await WriteFileAsync(Path.Join(library.Path, ".ADDONROOTVERSION"));

        var snapshot = ImportScanner.CreateSnapshot(root, null);
        var item = Assert.Single(ImportScanner.Scan(snapshot).Items);
        Assert.Equal(ImportPlanItemKind.Workshop, item.Kind);
        Assert.Equal(123UL, item.PublishedFileId);
        Assert.Throws<OperationCanceledException>(() => ImportScanner.Scan(snapshot, new CancellationToken(true)));
        if (OperatingSystem.IsWindows())
            Assert.DoesNotContain(root.EnumerateUserFileSystemEntries(),
                path => Path.GetRelativePath(library.Path, path).Contains(".addonroot", StringComparison.OrdinalIgnoreCase));
        Assert.IsType<WorkshopVpkAddon>(Assert.Single(root.ApplyImport(ImportScanner.Scan(snapshot)).Items).Addon);
        Assert.Empty(ImportScanner.Scan(ImportScanner.CreateSnapshot(root, null)).Items);
    }

    [Fact]
    public async Task UnreadableDirectoryIsNotMistakenForAnEmptyDirectory()
    {
        using var library = new TempDirectory();
        await using var root = CreateRoot(library.Path);
        var disappearing = Directory.CreateDirectory(Path.Join(library.Path, "gone"));
        var visible = Directory.CreateDirectory(Path.Join(library.Path, "visible"));
        await WriteFileAsync(Path.Join(visible.FullName, "visible.vpk"));
        using var entries = root.EnumerateUserFileSystemEntries().GetEnumerator();
        Assert.True(entries.MoveNext());
        disappearing.Delete();
        var remaining = new List<string>();
        while (entries.MoveNext()) remaining.Add(entries.Current);
        Assert.Contains(Path.Join(visible.FullName, "visible.vpk"), remaining);
        Assert.Empty(FileSystemUtils.FindEmptyDirectories(disappearing.FullName));
        Assert.Empty(ImportScanner.Scan(new ImportScanSnapshot(disappearing.FullName, null, [])).Items);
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
