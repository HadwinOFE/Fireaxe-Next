using System.Text;
using SteamDatabase.ValvePak;
using Xunit;

namespace FireAxe.Core.Tests;

public sealed class TempDirectory : IDisposable
{
    public string Path { get; } = System.IO.Path.Join(
        System.IO.Path.GetTempPath(), "fireaxe-tests-" + Guid.NewGuid().ToString("N"));

    public TempDirectory() => Directory.CreateDirectory(Path);

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); } catch { /* best effort */ }
    }
}

internal sealed class FakeDownloadService : IDownloadService
{
    public IDownloadItem Download(string url, string filePath) =>
        throw new NotSupportedException("Tests must not download.");

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public class LoadSaveIntegrationTests
{
    private static AddonRoot CreateRoot(string dir)
    {
        var root = new AddonRoot
        {
            TaskScheduler = TaskScheduler.Default,
            HttpClient = new HttpClient(new StubHttpMessageHandler()),
            DownloadService = new FakeDownloadService(),
            DirectoryPath = dir,
        };
        return root;
    }

    [Fact]
    public async Task LoadSave_Then_CreateSave_PreservesTree()
    {
        using var temp = new TempDirectory();
        var root = CreateRoot(temp.Path);
        using (root.BlockAutoCheck())
        {
            var group = AddonNode.Create<AddonGroup>(root);
            group.Name = "MyGroup";
            var local = AddonNode.Create<LocalVpkAddon>(root, group);
            local.Name = "LocalMod";
            local.IsEnabled = true;
            local.Priority = 5;
            local.AddTag("fav");
            var workshop = AddonNode.Create<WorkshopVpkAddon>(root, group);
            workshop.Name = "WorkshopMod";
            workshop.PublishedFileId = 31337;

            AddonRoot.SaveFileToDirectory(temp.Path, root.CreateSave());
        }
        await root.DisposeAsync();

        var root2 = CreateRoot(temp.Path);
        using (root2.BlockAutoCheck())
        {
            var save = AddonRoot.LoadFileFromDirectory(temp.Path);
            Assert.NotNull(save);
            root2.LoadSave(save);

            var group = Assert.IsType<AddonGroup>(Assert.Single(root2.Nodes));
            Assert.Equal("MyGroup", group.Name);
            Assert.Equal(2, group.Children.Count);

            var local = Assert.IsType<LocalVpkAddon>(group.Children[0]);
            Assert.Equal("LocalMod", local.Name);
            Assert.True(local.IsEnabled);
            Assert.Equal(5, local.Priority);
            Assert.Contains("fav", local.Tags);

            var workshop = Assert.IsType<WorkshopVpkAddon>(group.Children[1]);
            Assert.Equal("WorkshopMod", workshop.Name);
            Assert.Equal(31337UL, workshop.PublishedFileId);
        }
        await root2.DisposeAsync();
    }
}

public class VpkUtilsTests
{
    private static Package MakePackage(params (string Path, byte[] Data)[] files)
    {
        var pak = new Package();
        foreach (var (path, data) in files)
        {
            pak.AddFile(path, data);
        }
        return pak;
    }

    [Fact]
    public void GetAddonInfo_ParsesKv()
    {
        string kv = """
            "AddonInfo"
            {
                "addontitle" "My Mod"
                "AddonAuthor" "Hadwin"
                "addonVersion" "1.2"
                "addondescription" "A test mod"
            }
            """;
        using var pak = MakePackage(("addoninfo.txt", Encoding.UTF8.GetBytes(kv)));
        var info = VpkUtils.GetAddonInfo(pak);
        Assert.NotNull(info);
        Assert.Equal("My Mod", info.Title);
        Assert.Equal("Hadwin", info.Author);
        Assert.Equal("1.2", info.Version);
        Assert.Equal("A test mod", info.Description);
    }

    [Fact]
    public void GetAddonInfo_ReadsFirstMatchingRootKeyAndPreservesUnicode()
    {
        const string kv = """
            "AddonInfo"
            {
                "nested" { "addontitle" "not the title" }
                "AddonTitle" "测试模组"
                "addontitle" "duplicate"
                "AddonVersion" "01.20"
            }
            """;
        using var pak = MakePackage(("addoninfo.txt", Encoding.UTF8.GetBytes(kv)));
        var info = VpkUtils.GetAddonInfo(pak);
        Assert.NotNull(info);
        Assert.Equal("测试模组", info.Title);
        // Both ValveKeyValue 0.20 and 0.80 infer numeric scalars in KV1 text.
        Assert.Equal("1.2", info.Version);
        Assert.Null(info.Author);
        Assert.Null(info.Description);
    }

    [Fact]
    public void GetAddonInfo_Truncated_RecoversFields()
    {
        // Missing closing brace and the description value is cut off mid-string:
        // strict KeyValues parsing throws, tolerant extraction should recover.
        string kv = """
            "AddonInfo"
            {
                "addontitle" "My Mod"
                "addonauthor" "Hadwin"
                "addonversion" "1.2"
                "addondescription" "A test mo
            """;
        using var pak = MakePackage(("addoninfo.txt", Encoding.UTF8.GetBytes(kv)));
        var info = VpkUtils.GetAddonInfo(pak, "some/path/mod.vpk");
        Assert.NotNull(info);
        Assert.Equal("My Mod", info.Title);
        Assert.Equal("Hadwin", info.Author);
        Assert.Equal("1.2", info.Version);
        Assert.Equal("A test mo", info.Description);
    }

    [Fact]
    public void GetAddonInfo_Garbage_ReturnsNull()
    {
        using var pak = MakePackage(("addoninfo.txt", Encoding.UTF8.GetBytes("\"AddonInfo\" { \"addontitle")));
        Assert.Null(VpkUtils.GetAddonInfo(pak, "some/path/mod.vpk"));
    }

    [Fact]
    public void GetAddonInfo_Missing_ReturnsNull()
    {
        using var pak = MakePackage(("readme.txt", [1, 2, 3]));
        Assert.Null(VpkUtils.GetAddonInfo(pak));
    }

    [Fact]
    public void GetAddonImage_Roundtrip()
    {
        byte[] image = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];
        using var pak = MakePackage(("addonimage.jpg", image));
        Assert.Equal(image, VpkUtils.GetAddonImage(pak));
    }
}

public class ConflictCacheTests
{
    private static string WriteVpk(string path, string entryPath, int payloadLength)
    {
        using var pak = new Package();
        pak.AddFile(entryPath, new byte[payloadLength]);
        pak.Write(path);
        return path;
    }

    [Fact]
    public async Task ConflictCache_SameLengthAndMtime_StaysStale()
    {
        using var temp = new TempDirectory();
        string dirA = Path.Join(temp.Path, "a");
        string dirB = Path.Join(temp.Path, "b");
        Directory.CreateDirectory(dirA);
        Directory.CreateDirectory(dirB);

        var root = new AddonRoot
        {
            TaskScheduler = TaskScheduler.Default,
            HttpClient = new HttpClient(new StubHttpMessageHandler()),
            DownloadService = new FakeDownloadService(),
            DirectoryPath = temp.Path,
        };
        using (root.BlockAutoCheck())
        {
            var a = AddonNode.Create<LocalVpkAddon>(root);
            a.Name = "a";
            a.IsEnabled = true;
            var b = AddonNode.Create<LocalVpkAddon>(root);
            b.Name = "b";
            b.IsEnabled = true;

            // Both VPKs contain the same entry -> conflict.
            WriteVpk(a.VpkFilePath!, "scripts/shared.txt", 16);
            WriteVpk(b.VpkFilePath!, "scripts/shared.txt", 16);

            var first = await AddonConflictUtils.CheckVpkConflictsAsync(root.Nodes);
            Assert.True(first.HasConflict);

            // Replace b with non-conflicting content of identical length and
            // mtime: the (path, mtime, length) cache key cannot tell, so the
            // stale result is the documented current behavior.
            var info = new FileInfo(b.VpkFilePath!);
            long length = info.Length;
            DateTime mtime = info.LastWriteTimeUtc;
            WriteVpk(b.VpkFilePath!, "scripts/other0.txt", 16);
            Assert.Equal(length, new FileInfo(b.VpkFilePath!).Length);
            File.SetLastWriteTimeUtc(b.VpkFilePath!, mtime);

            var stale = await AddonConflictUtils.CheckVpkConflictsAsync(root.Nodes);
            Assert.True(stale.HasConflict);

            // Changing the length invalidates the cache entry.
            WriteVpk(b.VpkFilePath!, "scripts/other0.txt", 64);
            var refreshed = await AddonConflictUtils.CheckVpkConflictsAsync(root.Nodes);
            Assert.False(refreshed.HasConflict);
        }
        await root.DisposeAsync();
    }
}

public class NameSanitizationTests
{
    [Theory]
    [InlineData("a/b:c*d?e\"f<g>h|i\\j", "abcdefghij")]
    [InlineData("  leading", "leading")]
    [InlineData("trailing. ", "trailing")]
    [InlineData("CON", "")]
    [InlineData("normal name", "normal name")]
    public void SanitizeFileName_Cases(string input, string expected)
    {
        Assert.Equal(expected, FileSystemUtils.SanitizeFileName(input));
    }

    [Fact]
    public void GetUniqueFileName_DoesNotCollide()
    {
        using var temp = new TempDirectory();
        File.WriteAllText(Path.Join(temp.Path, "mod.vpk"), "x");
        string unique = FileSystemUtils.GetUniqueFileName("mod.vpk", temp.Path);
        Assert.NotEqual("mod.vpk", unique);
        Assert.False(File.Exists(Path.Join(temp.Path, unique)));
        Assert.Equal("free.vpk", FileSystemUtils.GetUniqueFileName("free.vpk", temp.Path));
    }

    [Theory]
    [InlineData("", "UNNAMED", true)]
    [InlineData(" . . ", "UNNAMED", true)]
    [InlineData("My Mod", "My Mod", false)]
    public void SanitizeName_Cases(string input, string expected, bool expectedEmpty)
    {
        string result = AddonNode.SanitizeName(input, out bool empty);
        Assert.Equal(expected, result);
        Assert.Equal(expectedEmpty, empty);
    }
}
