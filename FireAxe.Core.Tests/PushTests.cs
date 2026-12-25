using Xunit;

namespace FireAxe.Core.Tests;

// Upstream #46 + #44: Push reports the number of link files it actually
// created and the total size of their source VPKs.
public class PushTests
{
    private static AddonRoot CreateRoot(string dir, string gamePath, TaskScheduler? scheduler = null) => new()
    {
        TaskScheduler = scheduler ?? TaskScheduler.Default,
        HttpClient = new HttpClient(new StubHttpMessageHandler()),
        DownloadService = new FakeDownloadService(),
        DirectoryPath = dir,
        GamePath = gamePath,
    };

    private static string CreateGamePath(string tempPath)
    {
        string gamePath = Path.Join(tempPath, "game");
        Directory.CreateDirectory(Path.Join(gamePath, "left4dead2", "addons"));
        return gamePath;
    }

    private static string GetAddonsPath(string gamePath) =>
        Path.Join(gamePath, "left4dead2", "addons");

    private static LocalVpkAddon CreateLocalAddon(
        AddonRoot root, string name, int? fileSize, bool isEnabled)
    {
        var local = AddonNode.Create<LocalVpkAddon>(root);
        local.Name = name;
        if (fileSize is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(local.FullFilePath)!);
            File.WriteAllBytes(local.FullFilePath, new byte[fileSize.Value]);
        }
        local.IsEnabled = isEnabled;
        return local;
    }

    [Fact]
    public void StaleLockAllowsJournalRecoveryButLiveHandleRejectsConcurrentPush()
    {
        using var temp = new TempDirectory();
        var game = CreateGamePath(temp.Path);
        var path = PushRecovery.JournalPath(game) + ".lock";
        const string name = "fireaxe_link_1.vpk";
        string link = Path.Join(GetAddonsPath(game), name);
        string target = Path.Join(temp.Path, "old.vpk");
        File.CreateSymbolicLink(link, target);
        PushRecovery.Start(game, null, new() { [name] = target }, []).Stage();
        File.WriteAllText(path, "stale");

        using (PushRecovery.Acquire(game))
        {
            Assert.Throws<IOException>(() => PushRecovery.Acquire(game));
            Assert.False(PushRecovery.Recover(game));
            Assert.Equal(target, new FileInfo(link).LinkTarget);
            Assert.False(PushRecovery.HasJournal(game));
        }
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task PushUsesOnlyHighestPriorityEntryPerVpkAndPreservesTieOrder()
    {
        using var temp = new TempDirectory();
        string game = CreateGamePath(temp.Path);
        await using var root = CreateRoot(Path.Join(temp.Path, "root"), game);
        using var block = root.BlockAutoCheck();
        var source = CreateLocalAddon(root, "source", 4, true);
        var other = CreateLocalAddon(root, "other", 7, true);
        other.Priority = 2;
        var reference = AddonNode.Create<RefAddonNode>(root);
        reference.Name = "alias";
        reference.SourceAddonId = source.Id;
        reference.Priority = 3;
        reference.IsEnabled = true;

        var (result, signature) = await root.PushAsync();
        Assert.Equal(2, result.LinkedFileCount);
        Assert.Equal(11, result.TotalFileSize);
        Assert.Equal(source.FullFilePath, new FileInfo(Path.Join(GetAddonsPath(game), "fireaxe_link_1.vpk")).LinkTarget);
        Assert.Equal(signature, root.TryComputeInstalledGamePushPlanSignature());
        source.IsEnabled = false;
        Assert.Equal(signature, root.ComputeEffectivePushPlanSignature());
        source.IsEnabled = true;
        reference.Priority = 2;
        Assert.NotEqual(signature, root.ComputeEffectivePushPlanSignature());
        source.Priority = 2;
        Assert.Equal(signature, root.ComputeEffectivePushPlanSignature());
        other.IsEnabled = false;
        Assert.Equal(1, root.Push().LinkedFileCount);
        Assert.Single(Directory.EnumerateFiles(GetAddonsPath(game), "fireaxe_link_*.vpk"));
    }

    [Fact]
    public async Task SignatureTracksEffectiveHierarchyPriorityReferencesAndFileAvailability()
    {
        using var temp = new TempDirectory();
        await using var root = CreateRoot(Path.Join(temp.Path, "root"), CreateGamePath(temp.Path));
        using var block = root.BlockAutoCheck();
        var a = CreateLocalAddon(root, "A", 4, false);
        var b = CreateLocalAddon(root, "B", 5, false);
        var group = AddonNode.Create<AddonGroup>(root);
        group.Name = "Group";
        group.IsEnabled = true;
        var link = AddonNode.Create<RefAddonNode>(root, group);
        link.Name = "Link";
        link.SourceAddonId = a.Id;
        link.IsEnabled = true;
        string Signature() => root.ComputeEffectivePushPlanSignature();
        var baseline = Signature();
        group.IsEnabled = false;
        var empty = Signature();
        Assert.NotEqual(baseline, empty);
        group.IsEnabled = true;
        link.IsEnabled = false;
        Assert.Equal(empty, Signature());
        link.IsEnabled = true;
        Assert.Equal(baseline, Signature());
        link.SourceAddonId = b.Id;
        Assert.NotEqual(baseline, Signature());
        link.SourceAddonId = a.Id;
        group.Name = "Renamed";
        Directory.CreateDirectory(group.FullFilePath);
        link.Name = "Alias";
        group.Priority = 5;
        Assert.Equal(baseline, Signature());
        link.Priority = -5;
        Assert.Equal(baseline, Signature());
        b.IsEnabled = true;
        var both = Signature();
        b.Priority = -10;
        Assert.NotEqual(both, Signature());
        b.IsEnabled = false;
        Assert.Equal(baseline, Signature());
        File.Delete(a.FullFilePath);
        Assert.Equal(empty, Signature());
        File.WriteAllBytes(a.FullFilePath, new byte[4]);
        Assert.Equal(baseline, Signature());
    }

    [Fact]
    public async Task WorkshopPlanSurvivesReloadUntilConvertedToLocal()
    {
        using var temp = new TempDirectory();
        string game = CreateGamePath(temp.Path);
        string dir = Path.Join(temp.Path, "root");
        await using (var setup = CreateRoot(dir, game))
        {
            using var block = setup.BlockAutoCheck();
            var addon = AddonNode.Create<WorkshopVpkAddon>(setup);
            addon.Name = "A";
            addon.PublishedFileId = 1;
            addon.IsEnabled = true;
            Directory.CreateDirectory(addon.FullFilePath);
            File.WriteAllText(Path.Join(addon.FullFilePath, WorkshopVpkAddon.MetaInfoFileName),
                """{"PublishedFileId":1,"CurrentFile":"mod.vpk","TimeUpdated":1}""");
            File.WriteAllBytes(Path.Join(addon.FullFilePath, "mod.vpk"), [1]);
            setup.Save();
        }
        await using (var first = CreateRoot(dir, game))
        {
            using var block = first.BlockAutoCheck();
            first.LoadFile();
            Assert.Equal(1, (await first.PushAsync()).Result.LinkedFileCount);
        }
        // Like the UI scheduler, serialize Workshop and VPK check results on the same problem collection.
        var scheduler = new ConcurrentExclusiveSchedulerPair().ExclusiveScheduler;
        await using var root = CreateRoot(dir, game, scheduler);
        using var hold = root.BlockAutoCheck();
        root.LoadFile();
        var workshop = Assert.IsType<WorkshopVpkAddon>(Assert.Single(root.Nodes));
        Assert.Equal(Path.Join(workshop.FullFilePath, "mod.vpk"), workshop.VpkFilePath);
        var installed = root.TryComputeInstalledGamePushPlanSignature();
        Assert.Equal(root.ComputeEffectivePushPlanSignature(), installed);
        await Task.Factory.StartNew(() =>
        {
            root.Check();
            return root.CheckTask!;
        }, CancellationToken.None, TaskCreationOptions.None, scheduler).Unwrap();
        Assert.Equal(installed, root.ComputeEffectivePushPlanSignature());
        Assert.True((await workshop.ConvertToLocalAsync()).IsSucceeded);
        Assert.NotEqual(installed, root.ComputeEffectivePushPlanSignature());
        Assert.Equal(string.Empty, root.TryComputeInstalledGamePushPlanSignature());
    }

    [Fact]
    public async Task InstalledPlanChecksOrderRelativePathsAndUnlistedLinks()
    {
        using var temp = new TempDirectory();
        var game = CreateGamePath(temp.Path);
        await using var root = CreateRoot(Path.Join(temp.Path, "root"), game);
        using var block = root.BlockAutoCheck();
        var a = CreateLocalAddon(root, "A", 4, true);
        var b = CreateLocalAddon(root, "B", 5, true);
        b.Priority = 1;
        var (_, signature) = await root.PushAsync();
        Assert.Equal(signature, root.TryComputeInstalledGamePushPlanSignature());
        b.Priority = -1;
        Assert.NotEqual(root.ComputeEffectivePushPlanSignature(), root.TryComputeInstalledGamePushPlanSignature());
        b.Priority = 1;
        var dir = GetAddonsPath(game);
        var link = Path.Join(dir, "fireaxe_link_1.vpk");
        File.Delete(link);
        var relative = Path.GetRelativePath(dir, b.FullFilePath);
        File.CreateSymbolicLink(link, OperatingSystem.IsWindows() ? relative.ToUpperInvariant() : relative);
        Assert.Equal(signature, root.TryComputeInstalledGamePushPlanSignature());
        var list = GamePathUtils.GetAddonListPath(game);
        File.WriteAllText(list, "broken {");
        Assert.Equal(string.Empty, root.TryComputeInstalledGamePushPlanSignature());
        File.WriteAllText(list, "\"AddonList\" {}");
        Assert.Equal(string.Empty, root.TryComputeInstalledGamePushPlanSignature());
        root.GamePath = "";
        Assert.Null(root.TryComputeInstalledGamePushPlanSignature());
    }

    [Fact]
    public async Task PushAsyncPublishesCapturedPlanDespiteLaterChanges()
    {
        using var temp = new TempDirectory();
        string game = CreateGamePath(temp.Path);
        await using var root = CreateRoot(Path.Join(temp.Path, "root"), game);
        using var block = root.BlockAutoCheck();
        var addon = CreateLocalAddon(root, "Original", 7, true);
        string original = root.ComputeEffectivePushPlanSignature();
        var push = root.PushAsync();
        addon.IsEnabled = false;
        var (result, signature) = await push;
        Assert.Equal(1, result.LinkedFileCount);
        Assert.False(result.HasFailures);
        Assert.Equal(original, signature);
        Assert.NotEqual(signature, root.ComputeEffectivePushPlanSignature());
        addon.IsEnabled = true;
        Assert.Equal(signature, root.ComputeEffectivePushPlanSignature());
        root.GamePath = Path.Join(temp.Path, "different");
        Assert.NotEqual(signature, root.ComputeEffectivePushPlanSignature());
    }

    [Fact]
    public async Task Push_TwoEnabledFiles_CountsLinksAndTotalSize()
    {
        using var temp = new TempDirectory();
        string gamePath = CreateGamePath(temp.Path);
        var root = CreateRoot(Path.Join(temp.Path, "root"), gamePath);
        using (root.BlockAutoCheck())
        {
            CreateLocalAddon(root, "ModA", 100, isEnabled: true);
            CreateLocalAddon(root, "ModB", 250, isEnabled: true);

            var result = root.Push();

            Assert.False(result.HasFailures);
            Assert.Equal(2, result.LinkedFileCount);
            Assert.Equal(350, result.TotalFileSize);
            Assert.Equal(2,
                Directory.GetFiles(GetAddonsPath(gamePath), "fireaxe_link_*.vpk").Length);
        }
        await root.DisposeAsync();
    }

    [Fact]
    public async Task Push_DisabledAndMissingFiles_AreExcluded()
    {
        using var temp = new TempDirectory();
        string gamePath = CreateGamePath(temp.Path);
        var root = CreateRoot(Path.Join(temp.Path, "root"), gamePath);
        using (root.BlockAutoCheck())
        {
            CreateLocalAddon(root, "EnabledMod", 10, isEnabled: true);
            CreateLocalAddon(root, "DisabledMod", 999, isEnabled: false);
            CreateLocalAddon(root, "MissingMod", null, isEnabled: true);

            var result = root.Push();

            Assert.Empty(result.FailedItems);
            Assert.Equal(1, result.LinkedFileCount);
            Assert.Equal(10, result.TotalFileSize);
            Assert.Single(
                Directory.GetFiles(GetAddonsPath(gamePath), "fireaxe_link_*.vpk"));
        }
        await root.DisposeAsync();
    }

    [Fact]
    public async Task Push_UnavailableSelectionClearsManagedLinks()
    {
        using var temp = new TempDirectory();
        string game = CreateGamePath(temp.Path);
        await using var root = CreateRoot(Path.Join(temp.Path, "root"), game);
        using var block = root.BlockAutoCheck();
        var list = GamePathUtils.GetAddonListPath(game);
        var dir = GetAddonsPath(game);
        var manual = Path.Join(dir, "fireaxe_link_1.vpk");
        File.WriteAllText(manual, "manual");
        File.WriteAllText(list, "\"AddonList\"\n{\n\"fireaxe_link_1.vpk\" \"0\"\n}");
        var old = CreateLocalAddon(root, "Old", 3, true);
        root.Push();
        string link = Path.Join(dir, "fireaxe_link_2.vpk");
        old.IsEnabled = false;
        CreateLocalAddon(root, "Missing", null, true);
        var workshop = AddonNode.Create<WorkshopVpkAddon>(root);
        workshop.Name = "Workshop";
        workshop.IsEnabled = true;
        var reference = AddonNode.Create<RefAddonNode>(root);
        reference.Name = "Ref";
        reference.IsEnabled = true;
        int pushed = 0;
        root.Pushed += () => pushed++;
        var result = root.Push();
        Assert.False(result.HasFailures);
        Assert.Equal(0, result.LinkedFileCount);
        Assert.False(File.Exists(link));
        Assert.Equal(1, pushed);
        Assert.Equal(manual, Assert.Single(Directory.GetFiles(dir)));
        Assert.Equal("manual", File.ReadAllText(manual));
        Assert.Matches(@"""fireaxe_link_1\.vpk""\s+""0""", File.ReadAllText(list));
        Assert.DoesNotContain("fireaxe_link_2", File.ReadAllText(list));
    }

    [Fact]
    public async Task Push_PendingSourceIsExcluded()
    {
        using var temp = new TempDirectory();
        string game = CreateGamePath(temp.Path);
        await using var root = CreateRoot(Path.Join(temp.Path, "root"), game);
        using var block = root.BlockAutoCheck();
        var source = CreateLocalAddon(root, "Source", 3, false);
        var reference = AddonNode.Create<RefAddonNode>(root);
        reference.Name = "Ref";
        reference.SourceAddonId = source.Id;
        reference.IsEnabled = true;
        root.Push();
        var batch = root.Deletions.Begin([source], DeletionMode.Permanent)!;
        var result = root.Push();
        Assert.True(batch.Undo());
        await batch.Completion;
        Assert.False(result.HasFailures);
        Assert.Empty(Directory.GetFiles(GetAddonsPath(game)));
    }

    [Fact]
    public async Task Push_ZeroEnabled_ReturnsZeroCountAndSize()
    {
        using var temp = new TempDirectory();
        string gamePath = CreateGamePath(temp.Path);
        var root = CreateRoot(Path.Join(temp.Path, "root"), gamePath);
        using (root.BlockAutoCheck())
        {
            CreateLocalAddon(root, "DisabledMod", 123, isEnabled: false);

            var result = root.Push();

            Assert.Equal(0, result.LinkedFileCount);
            Assert.Equal(0, result.TotalFileSize);
            Assert.Empty(
                Directory.GetFiles(GetAddonsPath(gamePath), "fireaxe_link_*.vpk"));
        }
        await root.DisposeAsync();
    }

    [Fact]
    public async Task Push_RepeatedPush_IsIdempotent()
    {
        using var temp = new TempDirectory();
        string gamePath = CreateGamePath(temp.Path);
        var root = CreateRoot(Path.Join(temp.Path, "root"), gamePath);
        using (root.BlockAutoCheck())
        {
            CreateLocalAddon(root, "ModA", 100, isEnabled: true);
            CreateLocalAddon(root, "ModB", 250, isEnabled: true);

            var first = root.Push();
            var second = root.Push();

            Assert.Equal(first.LinkedFileCount, second.LinkedFileCount);
            Assert.Equal(first.TotalFileSize, second.TotalFileSize);
            Assert.Equal(2, second.LinkedFileCount);
            Assert.Equal(350, second.TotalFileSize);
            Assert.Equal(2,
                Directory.GetFiles(GetAddonsPath(gamePath), "fireaxe_link_*.vpk").Length);
        }
        await root.DisposeAsync();
    }

    [Fact]
    public async Task Push_RoundTripsDisabledManualEntryAndLinkPriority()
    {
        using var temp = new TempDirectory();
        string game = CreateGamePath(temp.Path);
        await using var root = CreateRoot(Path.Join(temp.Path, "root"), game);
        using var block = root.BlockAutoCheck();
        string list = GamePathUtils.GetAddonListPath(game);
        File.WriteAllText(list, "\"AddonList\"\n{\n\"手动.vpk\" \"0\"\n}");
        CreateLocalAddon(root, "First", 10, true).Priority = 1;
        var second = CreateLocalAddon(root, "Second", 20, true);
        second.Priority = 5;

        Assert.Equal(2, root.Push().LinkedFileCount);
        string text = File.ReadAllText(list);
        Assert.StartsWith("\"AddonList\"", text.TrimStart());
        Assert.Matches(@"""手动\.vpk""\s+""0""", text);
        Assert.Matches(@"""fireaxe_link_1\.vpk""\s+""1""\s+""fireaxe_link_2\.vpk""\s+""1""", text);
        Assert.Equal(second.FullFilePath, new FileInfo(Path.Join(GetAddonsPath(game), "fireaxe_link_1.vpk")).LinkTarget);
        Assert.Equal(2, root.Push().LinkedFileCount);
        Assert.Equal(text, File.ReadAllText(list));
    }

    [Fact]
    public async Task Push_LockedAddonList_OnWindows_RestoresPreviousPlan()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // Unix permits replacing an open file.
        }

        using var temp = new TempDirectory();
        string game = CreateGamePath(temp.Path);
        await using var root = CreateRoot(Path.Join(temp.Path, "root"), game);
        using var block = root.BlockAutoCheck();
        var old = CreateLocalAddon(root, "Old", 9, true);
        root.Push();
        var list = GamePathUtils.GetAddonListPath(game);
        var previous = File.ReadAllBytes(list);
        old.IsEnabled = false;
        var next = CreateLocalAddon(root, "Next", 10, true);
        using (File.Open(list, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var ex = Assert.Throws<PushRollbackException>(() => root.Push());
            Assert.True(ex.Restored);
            Assert.True(ex.InnerException is IOException or UnauthorizedAccessException);
        }
        Assert.Equal(previous, File.ReadAllBytes(list));
        string link = Assert.Single(Directory.GetFiles(GetAddonsPath(game)));
        Assert.Equal(old.FullFilePath, new FileInfo(link).LinkTarget);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(list)!, "*.tmp"));
        Assert.False(root.Push().HasFailures);
        Assert.Equal(next.FullFilePath, new FileInfo(link).LinkTarget);
    }

    [Fact]
    public async Task Push_ListWriteFailure_RestoresOldLinksAndLeavesForeignFilesUntouched()
    {
        using var temp = new TempDirectory();
        string game = CreateGamePath(temp.Path);
        string dir = GetAddonsPath(game);
        string list = GamePathUtils.GetAddonListPath(game);
        await using var root = CreateRoot(Path.Join(temp.Path, "root"), game);
        using var block = root.BlockAutoCheck();
        var old = CreateLocalAddon(root, "Old", 20, true);
        File.WriteAllText(list, "\"AddonList\"\n{\n\"manual.vpk\" \"1\"\n}");
        string manual = Path.Join(dir, "manual.vpk");
        File.WriteAllText(manual, "untouched");
        string foreign = Path.Join(dir, "third-party.vpk");
        File.CreateSymbolicLink(foreign, manual);
        root.Push();
        byte[] previous = File.ReadAllBytes(list);
        old.IsEnabled = false;
        CreateLocalAddon(root, "New", 30, true);
        CreateLocalAddon(root, "Extra", 40, true);
        bool pushed = false;
        root.Pushed += () => pushed = true;
        string first = Path.Join(dir, "fireaxe_link_1.vpk");
        string second = Path.Join(dir, "fireaxe_link_2.vpk");
        bool attempted = false;
        var error = Assert.Throws<PushRollbackException>(() => root.Push(
            (path, target) => File.CreateSymbolicLink(path, target),
            (path, text) =>
            {
                attempted = File.Exists(second) && new FileInfo(first).LinkTarget != old.FullFilePath;
                throw new IOException("Simulated list write failure");
            }));
        Assert.True(attempted);
        Assert.True(error.Restored);
        Assert.False(pushed);
        Assert.Equal(previous, File.ReadAllBytes(list));
        Assert.Equal(old.FullFilePath, new FileInfo(first).LinkTarget);
        Assert.False(File.Exists(second));
        Assert.Equal("untouched", File.ReadAllText(manual));
        Assert.Equal(manual, new FileInfo(foreign).LinkTarget);
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Push_LinkFailure_RollsBackOnlyWhenAllFail(bool allFail)
    {
        using var temp = new TempDirectory();
        string game = CreateGamePath(temp.Path);
        await using var root = CreateRoot(Path.Join(temp.Path, "root"), game);
        using var block = root.BlockAutoCheck();
        var old = CreateLocalAddon(root, "Old", 9, true);
        root.Push();
        var list = GamePathUtils.GetAddonListPath(game);
        var previous = File.ReadAllBytes(list);
        old.IsEnabled = false;
        var bad = CreateLocalAddon(root, "Bad", 15, true);
        var good = CreateLocalAddon(root, "Good", 12, true);
        void Create(string path, string target)
        {
            if (allFail || target == bad.FullFilePath)
            {
                throw new UnauthorizedAccessException("Simulated link error");
            }
            File.CreateSymbolicLink(path, target);
        }

        if (allFail)
        {
            var ex = Assert.Throws<PushRollbackException>(() => root.Push(Create, FileSystemUtils.AtomicWriteAllText));
            Assert.True(ex.Restored);
            Assert.Equal(previous, File.ReadAllBytes(list));
        }
        else
        {
            var result = root.Push(Create, FileSystemUtils.AtomicWriteAllText);
            Assert.Equal(bad.FullFilePath, Assert.Single(result.FailedItems).TargetPath);
            Assert.Equal(1, result.LinkedFileCount);
            Assert.Equal(12, result.TotalFileSize);
        }
        string link = Assert.Single(Directory.GetFiles(GetAddonsPath(game)));
        Assert.Equal(allFail ? old.FullFilePath : good.FullFilePath, new FileInfo(link).LinkTarget);
        Assert.Contains(Path.GetFileName(link), File.ReadAllText(list));
    }

    [Fact]
    public async Task Push_RollbackConflict_DoesNotOverwriteReplacementFile()
    {
        using var temp = new TempDirectory();
        string game = CreateGamePath(temp.Path);
        await using var root = CreateRoot(Path.Join(temp.Path, "root"), game);
        using var block = root.BlockAutoCheck();
        var old = CreateLocalAddon(root, "Old", 9, true);
        root.Push();
        var dir = GetAddonsPath(game);
        var link = Assert.Single(Directory.GetFiles(dir));
        var error = Assert.Throws<PushRollbackException>(() => root.Push(
            (path, target) => File.CreateSymbolicLink(path, target),
            (_, _) =>
            {
                File.Delete(link);
                File.WriteAllText(link, "replacement");
                throw new IOException("Simulated interference");
            }));
        Assert.False(error.Restored);
        Assert.Equal("replacement", File.ReadAllText(link));
        Assert.Equal(old.FullFilePath, new FileInfo(Assert.Single(Directory.GetFiles(dir, "*.tmp"))).LinkTarget);
    }

    [Theory]
    [InlineData(1314)]
    [InlineData(5)]
    public async Task Push_DeniedProbe_LeavesOldPlanInPlace(int code)
    {
        using var temp = new TempDirectory();
        string game = CreateGamePath(temp.Path);
        await using var root = CreateRoot(Path.Join(temp.Path, "root"), game);
        using var block = root.BlockAutoCheck();
        var old = CreateLocalAddon(root, "Old", 9, true);
        root.Push();
        string link = Assert.Single(Directory.GetFiles(GetAddonsPath(game)));
        string list = GamePathUtils.GetAddonListPath(game);
        byte[] previous = File.ReadAllBytes(list);
        old.IsEnabled = false;
        var next = CreateLocalAddon(root, "Next", 10, true);
        bool pushed = false;
        root.Pushed += () => pushed = true;
        var error = Assert.Throws<PushPermissionException>(() => root.Push(
            (_, _) => throw new InvalidOperationException(), (_, _) => throw new InvalidOperationException(),
            (path, target) =>
            {
                Assert.Equal(GetAddonsPath(game), Path.GetDirectoryName(path));
                Assert.Equal(next.FullFilePath, target);
                Assert.Equal(old.FullFilePath, new FileInfo(link).LinkTarget);
                if (code == 5) throw new UnauthorizedAccessException();
                throw new IOException("Privilege not held", unchecked((int)0x80070522));
            }));
        Assert.Equal(code, error.InnerException!.HResult & 0xffff);
        Assert.False(pushed);
        Assert.Equal(previous, File.ReadAllBytes(list));
        Assert.Equal(link, Assert.Single(Directory.GetFiles(GetAddonsPath(game))));
        Assert.Equal(old.FullFilePath, new FileInfo(link).LinkTarget);
    }

    [Fact]
    public async Task Push_EmptyPlan_DoesNotRequireLinkPermission()
    {
        using var temp = new TempDirectory();
        string game = CreateGamePath(temp.Path);
        await using var root = CreateRoot(Path.Join(temp.Path, "root"), game);
        void Deny(string path, string target) => throw new UnauthorizedAccessException();
        Assert.Equal(0, root.Push(Deny, FileSystemUtils.AtomicWriteAllText, Deny).LinkedFileCount);
    }

    [Fact]
    public async Task Push_NewRootRecoversInterruptedStagingBeforeProcessingUnavailablePlan()
    {
        using var temp = new TempDirectory();
        string game = CreateGamePath(temp.Path);
        var dir = GetAddonsPath(game);
        var old = new Dictionary<string, string>
        {
            ["fireaxe_link_1.vpk"] = Path.Join(temp.Path, "old1"),
            ["fireaxe_link_2.vpk"] = Path.Join(temp.Path, "old2")
        };
        foreach (var pair in old) File.CreateSymbolicLink(Path.Join(dir, pair.Key), pair.Value);
        var transaction = PushRecovery.Start(game, null, old, []);
        var first = old.Keys.First();
        File.Move(Path.Join(dir, first), transaction.Backup(first));

        await using var root = CreateRoot(Path.Join(temp.Path, "root"), game);
        using var block = root.BlockAutoCheck();
        CreateLocalAddon(root, "Missing", null, true);
        Assert.False(root.Push().HasFailures);
        Assert.Empty(Directory.GetFiles(dir));
        Assert.True(File.Exists(GamePathUtils.GetAddonListPath(game)));
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
    }

    [Theory]
    [InlineData("linking", false)]
    [InlineData("ready", false)]
    [InlineData("committed", true)]
    [InlineData("cleanup", true)]
    public void Recovery_UsesAtomicCommitEvenWithIdenticalListsAndIsIdempotent(string stop, bool committed)
    {
        using var temp = new TempDirectory();
        string game = CreateGamePath(temp.Path);
        var dir = GetAddonsPath(game);
        var list = GamePathUtils.GetAddonListPath(game);
        const string text = "\"AddonList\"\n{\n\"manual.vpk\" \"0\"\n}";
        File.WriteAllText(list, text);
        var manual = Path.Join(dir, "manual.vpk");
        File.WriteAllText(manual, "manual content");
        var foreign = Path.Join(dir, "other.tmp");
        File.CreateSymbolicLink(foreign, manual);
        var old = new Dictionary<string, string>();
        var next = new Dictionary<string, string>();
        for (int i = 1; i <= 2; i++)
        {
            var name = $"fireaxe_link_{i}.vpk";
            old[name] = Path.Join(temp.Path, $"old{i}.vpk");
            next[name] = Path.Join(temp.Path, $"new{i}.vpk");
            File.CreateSymbolicLink(Path.Join(dir, name), old[name]);
        }
        var transaction = PushRecovery.Start(game, File.ReadAllBytes(list), old, next);
        transaction.Stage();
        foreach (var pair in next)
        {
            File.CreateSymbolicLink(Path.Join(dir, pair.Key), pair.Value);
            if (stop == "linking") break;
        }
        if (stop != "linking") transaction.Prepare(next, text, FileSystemUtils.AtomicWriteAllText);
        if (committed) transaction.Commit();
        if (stop == "cleanup") File.Delete(transaction.Backup(old.Keys.First()));

        Assert.Equal(committed, PushRecovery.Recover(game));
        Assert.False(PushRecovery.Recover(game));
        foreach (var pair in committed ? next : old)
            Assert.Equal(pair.Value, new FileInfo(Path.Join(dir, pair.Key)).LinkTarget);
        Assert.Equal(text, File.ReadAllText(list));
        Assert.Equal("manual content", File.ReadAllText(manual));
        Assert.Equal(manual, new FileInfo(foreign).LinkTarget);
        Assert.Equal(foreign, Assert.Single(Directory.GetFiles(dir, "*.tmp")));
        Assert.Equal(list, Assert.Single(Directory.GetFiles(Path.GetDirectoryName(list)!)));
    }

    [Theory]
    [InlineData("journal")]
    [InlineData("list")]
    [InlineData("link")]
    [InlineData("backup")]
    [InlineData("candidate")]
    [InlineData("committed")]
    public async Task Push_UnknownOrExternallyModifiedStateStopsBeforeAnyCleanup(string change)
    {
        using var temp = new TempDirectory();
        string game = CreateGamePath(temp.Path);
        var dir = GetAddonsPath(game);
        var list = GamePathUtils.GetAddonListPath(game);
        var journal = Path.Join(Path.GetDirectoryName(list), PushRecovery.JournalName);
        const string name = "fireaxe_link_1.vpk";
        string path = Path.Join(dir, name);
        string manual = Path.Join(dir, "manual.vpk");
        File.WriteAllText(manual, "manual");
        File.CreateSymbolicLink(path, manual);
        var next = new Dictionary<string, string> { [name] = Path.Join(temp.Path, "new.vpk") };
        var transaction = PushRecovery.Start(game, null, new() { [name] = manual }, next);
        transaction.Stage();
        File.CreateSymbolicLink(path, next[name]);
        transaction.Prepare(next, "\"AddonList\"\n{\n}", FileSystemUtils.AtomicWriteAllText);
        var backup = transaction.Backup(name);
        switch (change)
        {
            case "journal": File.WriteAllText(journal, "{}"); break;
            case "list": File.WriteAllText(list, "external"); break;
            case "link": File.Delete(path); File.WriteAllText(path, "replacement"); break;
            case "backup": File.Delete(backup); File.WriteAllText(backup, "foreign"); break;
            case "candidate": File.Delete(Assert.Single(Directory.GetFiles(Path.GetDirectoryName(list)!, "*.tmp"))); break;
            case "committed":
                transaction.Commit();
                File.Delete(path);
                File.CreateSymbolicLink(path, manual);
                break;
        }
        await using var root = CreateRoot(Path.Join(temp.Path, "root"), game);
        Assert.Throws<PushRecoveryException>(() => root.Push());
        Assert.Throws<PushRecoveryException>(() => root.Push());
        Assert.True(File.Exists(journal));
        Assert.Equal("manual", File.ReadAllText(manual));
        if (change == "list") Assert.Equal("external", File.ReadAllText(list));
        if (change == "link") Assert.Equal("replacement", File.ReadAllText(path));
        else Assert.Equal(change == "committed" ? manual : next[name], new FileInfo(path).LinkTarget);
        if (change == "backup") Assert.Equal("foreign", File.ReadAllText(backup));
        else Assert.Equal(manual, new FileInfo(backup).LinkTarget);
    }

    [Fact]
    public async Task Push_InvalidGamePath_Throws()
    {
        using var temp = new TempDirectory();
        var root = CreateRoot(
            Path.Join(temp.Path, "root"),
            Path.Join(temp.Path, "not-a-game"));
        using (root.BlockAutoCheck())
        {
            CreateLocalAddon(root, "ModA", 100, isEnabled: true);

            Assert.Throws<InvalidGamePathException>(() => root.Push());
        }
        await root.DisposeAsync();
    }
}
