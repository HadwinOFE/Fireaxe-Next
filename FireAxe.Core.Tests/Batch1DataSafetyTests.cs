using System.Text;
using Newtonsoft.Json;
using Xunit;

namespace FireAxe.Core.Tests;

public class Batch1DataSafetyTests
{
    private static AddonRoot CreateRoot(string dir) => new()
    {
        TaskScheduler = TaskScheduler.Default,
        HttpClient = new HttpClient(new StubHttpMessageHandler()),
        DownloadService = new FakeDownloadService(),
        DirectoryPath = dir,
    };

    [Fact]
    public void AtomicWriteAllText_CreateAndOverwrite_NoTempLeftovers_Utf8NoBom()
    {
        using var temp = new TempDirectory();
        string path = Path.Join(temp.Path, "sub", "file.json");

        FileSystemUtils.AtomicWriteAllText(path, "第一版");
        Assert.Equal("第一版", File.ReadAllText(path));
        FileSystemUtils.AtomicWriteAllText(path, "v2");
        Assert.Equal("v2", File.ReadAllText(path));

        var bytes = File.ReadAllBytes(path);
        Assert.Equal(Encoding.UTF8.GetBytes("v2"), bytes);
        Assert.Empty(Directory.EnumerateFiles(Path.Join(temp.Path, "sub"), "*.tmp"));
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../x.png")]
    [InlineData("a/../../x.png")]
    [InlineData("a\\..\\..\\x.png")]
    [InlineData("/abs/x.png")]
    [InlineData("C:x.png")]
    [InlineData("C:\\x.png")]
    [InlineData(".")]
    [InlineData("a/..")]
    public void CustomImagePath_BlocksTraversal(string bad)
    {
        using var temp = new TempDirectory();
        var root = CreateRoot(temp.Path);
        using (root.BlockAutoCheck())
        {
            var local = AddonNode.Create<LocalVpkAddon>(root);
            local.Name = "L";
            Assert.ThrowsAny<Exception>(() => local.CustomImagePath = bad);
            Assert.Null(local.CustomImagePath);
        }
    }

    [Fact]
    public void CustomImagePath_AllowsValidSubpath()
    {
        using var temp = new TempDirectory();
        var root = CreateRoot(temp.Path);
        using (root.BlockAutoCheck())
        {
            var local = AddonNode.Create<LocalVpkAddon>(root);
            local.Name = "L";
            local.CustomImagePath = "sub/cover.png";
            Assert.Equal("sub/cover.png", local.CustomImagePath);
            Assert.NotNull(local.CustomImageFullPath);
        }
    }

    [Fact]
    public void WorkshopMetaInfo_BlocksTraversalAndNonVpk()
    {
        foreach (var bad in new[] { "../../x.vpk", "sub/mod.vpk", "sub\\mod.vpk", "mod.txt", ".vpk", "", "a:b.vpk" })
        {
            Assert.Throws<ArgumentException>(() => new WorkshopVpkMetaInfo { PublishedFileId = 1, TimeUpdated = 1, CurrentFile = bad });
            string json = JsonConvert.SerializeObject(new { PublishedFileId = 1, TimeUpdated = 1, CurrentFile = bad });
            Assert.ThrowsAny<Exception>(() => JsonConvert.DeserializeObject<WorkshopVpkMetaInfo>(json, WorkshopVpkAddon.s_metaInfoJsonSettings));
        }
        var ok = new WorkshopVpkMetaInfo { PublishedFileId = 1, TimeUpdated = 1, CurrentFile = "my_mod.vpk" };
        Assert.Equal("my_mod.vpk", ok.CurrentFile);
    }

    [Fact]
    public void LoadFileFromDirectory_CorruptJson_QuarantinesBrokenAddonRoot()
    {
        using var temp = new TempDirectory();
        string savePath = Path.Join(temp.Path, AddonRoot.SaveFileName);
        File.WriteAllText(savePath, "{ not valid json");
        string backupDir = Path.Join(temp.Path, AddonRoot.AddonRootDirectoryName, AddonRoot.BackupDirectoryName);

        Assert.Throws<AddonRootDeserializationException>(() => AddonRoot.LoadFileFromDirectory(temp.Path));
        var first = Assert.Single(Directory.EnumerateFiles(backupDir, "broken_*.addonroot"));
        Assert.Equal("{ not valid json", File.ReadAllText(first));
        // The original is untouched.
        Assert.Equal("{ not valid json", File.ReadAllText(savePath));

        Assert.Throws<AddonRootDeserializationException>(() => AddonRoot.LoadFileFromDirectory(temp.Path));
        Assert.Single(Directory.EnumerateFiles(backupDir, "broken_*.addonroot"));
    }

    [Fact]
    public void LoadFile_LossyTraversalPath_BacksUpOriginalAndKeepsSaving()
    {
        using var temp = new TempDirectory();
        var save = new AddonRootSave
        {
            Nodes = [new LocalVpkAddonSave { Name = "L", CustomImagePath = "a/../../x.png" }],
        };
        string original = AddonRoot.Serialize(save);
        File.WriteAllText(Path.Join(temp.Path, AddonRoot.SaveFileName), original);

        var root = CreateRoot(temp.Path);
        using (root.BlockAutoCheck())
        {
            root.LoadFile();
            var local = Assert.IsType<LocalVpkAddon>(Assert.Single(root.Nodes));
            Assert.Null(local.CustomImagePath);
            Assert.True(root.RequestSave);
            var backup = Assert.Single(Directory.EnumerateFiles(root.BackupDirectoryPath, "lossy_load_*.addonroot"));
            Assert.Equal(original, File.ReadAllText(backup));
        }
    }

    [Fact]
    public void LoadFile_CleanSave_ClearsRequestSave_UntilModified()
    {
        using var temp = new TempDirectory();
        var root = CreateRoot(temp.Path);
        using (root.BlockAutoCheck())
        {
            var local = AddonNode.Create<LocalVpkAddon>(root);
            local.Name = "L";
            root.Save();
        }

        var root2 = CreateRoot(temp.Path);
        using (root2.BlockAutoCheck())
        {
            root2.LoadFile();
            Assert.False(root2.RequestSave);
            var node = AddonNode.Create<LocalVpkAddon>(root2);
            node.Name = "L2";
            Assert.True(root2.RequestSave);
        }
    }
}
