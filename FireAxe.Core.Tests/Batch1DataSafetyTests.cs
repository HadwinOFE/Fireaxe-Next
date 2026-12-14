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
    public async Task LoadFile_LockedFile_RemainsProtectedAfterUnlock()
    {
        using var temp = new TempDirectory();
        await using var root = CreateRoot(temp.Path);
        var path = Path.Join(temp.Path, AddonRoot.SaveFileName);
        const string original = """{"CustomTags":["original"]}""";
        File.WriteAllText(path, original);
        var pending = root.CaptureAsyncSaveAction()!;

        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => root.LoadFile());
        }

        root.RequestSave = true;
        Assert.False(root.CanSave);
        Assert.Null(root.CaptureAsyncSaveAction());
        Assert.Throws<InvalidOperationException>(() => root.Save());
        await Assert.ThrowsAsync<InvalidOperationException>(() => pending(CancellationToken.None));
        await ((ISaveable)root).SaveBeforeLeavingAsync(_ => throw new Exception("Unexpected prompt"));
        Assert.Equal(original, File.ReadAllText(path));
        Assert.Equal(0, root.WrittenSaveCount);
    }

    [Fact]
    public async Task LoadFile_MissingFile_CanSaveNewLibrary()
    {
        using var temp = new TempDirectory();
        await using var root = CreateRoot(temp.Path);
        root.LoadFile();
        Assert.True(root.CanSave);
        Assert.True(root.RequestSave);
        root.AddCustomTag("new");
        await root.CaptureAsyncSaveAction()!(CancellationToken.None);
        Assert.Contains("new", AddonRoot.LoadFileFromDirectory(temp.Path)!.CustomTags);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LoadFile_RequiredBackupFails_BlocksOverwrite(bool higherVersion)
    {
        using var temp = new TempDirectory();
        await using var root = CreateRoot(temp.Path);
        using var block = root.BlockAutoCheck();
        var path = Path.Join(temp.Path, AddonRoot.SaveFileName);
        var original = higherVersion ? """{"UnknownFutureField":"preserve"}""" :
            AddonRoot.Serialize(new AddonRootSave
            {
                Nodes = [new LocalVpkAddonSave { Name = "L", CustomImagePath = "../image.png" }]
            });
        File.WriteAllText(path, original);
        // A file in place of the backup directory fails even under an admin account.
        File.WriteAllText(root.BackupDirectoryPath, "blocked");
        Assert.Throws<SaveBackupException>(() => root.LoadFile(higherVersion));
        Assert.False(root.CanSave);
        Assert.Null(root.CaptureAsyncSaveAction());
        Assert.Throws<InvalidOperationException>(() => root.Save());
        Assert.Equal(original, File.ReadAllText(path));
        Assert.False(File.Exists(Path.Join(temp.Path, AddonRoot.VersionFileName)));
    }

    [Fact]
    public async Task LoadFile_HigherVersion_ReusesByteIdenticalBackup()
    {
        using var temp = new TempDirectory();
        var original = Encoding.UTF8.GetBytes("""{"UnknownFutureField":"preserve"}""");
        File.WriteAllBytes(Path.Join(temp.Path, AddonRoot.SaveFileName), original);
        for (int index = 0; index < 2; index++)
        {
            await using var root = CreateRoot(temp.Path);
            root.LoadFile(higherVersion: true);
            Assert.True(root.CanSave);
            Assert.True(root.RequestSave);
            var backup = Assert.Single(Directory.GetFiles(root.BackupDirectoryPath, "higher_version_*.addonroot"));
            Assert.Equal(original, File.ReadAllBytes(backup));
        }
    }

    [Theory]
    [InlineData(SaveFailureChoice.Cancel)]
    [InlineData(SaveFailureChoice.Discard)]
    [InlineData(SaveFailureChoice.Retry)]
    public async Task SaveBeforeLeaving_RespectsUserDecision(SaveFailureChoice choice)
    {
        using var temp = new TempDirectory();
        await using var root = CreateRoot(temp.Path);
        root.LoadFile();
        root.AddCustomTag("unsaved");
        string path = Path.Join(temp.Path, AddonRoot.SaveFileName);
        Directory.CreateDirectory(path);
        int prompts = 0;
        bool leave = await ((ISaveable)root).SaveBeforeLeavingAsync(error =>
        {
            Assert.True(error is IOException or UnauthorizedAccessException);
            Assert.Equal(1, ++prompts);
            Directory.Delete(path);
            return Task.FromResult(choice);
        });
        Assert.Equal(1, prompts);
        Assert.Equal(choice != SaveFailureChoice.Cancel, leave);
        Assert.Equal(choice != SaveFailureChoice.Retry, root.RequestSave);
        Assert.Contains("unsaved", root.CustomTags);
        if (choice == SaveFailureChoice.Retry)
        {
            Assert.Contains("unsaved", AddonRoot.LoadFileFromDirectory(temp.Path)!.CustomTags);
        }
        else
        {
            Assert.False(File.Exists(path));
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
