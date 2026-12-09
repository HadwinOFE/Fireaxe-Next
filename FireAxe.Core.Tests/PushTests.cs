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
