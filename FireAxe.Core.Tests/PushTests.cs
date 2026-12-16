using Xunit;

namespace FireAxe.Core.Tests;

// Upstream #46 + #44: Push reports the number of link files it actually
// created and the total size of their source VPKs.
public class PushTests
{
    private static AddonRoot CreateRoot(string dir, string gamePath) => new()
    {
        TaskScheduler = TaskScheduler.Default,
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

            Assert.Equal(1, result.LinkedFileCount);
            Assert.Equal(10, result.TotalFileSize);
            Assert.Single(
                Directory.GetFiles(GetAddonsPath(gamePath), "fireaxe_link_*.vpk"));
        }
        await root.DisposeAsync();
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
        CreateLocalAddon(root, "Second", 20, true).Priority = 5;

        Assert.Equal(2, root.Push().LinkedFileCount);
        string text = File.ReadAllText(list);
        Assert.StartsWith("\"AddonList\"", text.TrimStart());
        Assert.Matches(@"""手动\.vpk""\s+""0""", text);
        Assert.Matches(@"""fireaxe_link_2\.vpk""\s+""1""\s+""fireaxe_link_1\.vpk""\s+""1""", text);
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
