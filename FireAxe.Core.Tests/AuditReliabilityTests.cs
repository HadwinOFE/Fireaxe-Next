using System.ComponentModel;
using SteamDatabase.ValvePak;
using Xunit;

namespace FireAxe.Core.Tests;

public class AuditReliabilityTests
{
    private static AddonRoot CreateRoot(string path) => new()
    {
        DirectoryPath = path,
        TaskScheduler = TaskScheduler.Default,
        DownloadService = new FakeDownloadService(),
    };

    private static T Add<T>(AddonRoot root, string name, AddonGroup? group = null) where T : AddonNode
    {
        var node = AddonNode.Create<T>(root, group);
        node.Name = name;
        if (node is AddonGroup) Directory.CreateDirectory(node.FullFilePath);
        return node;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateLinkedFileCollisionRestoresContentSidecarsAndModel(bool move)
    {
        using var library = new TempDirectory();
        await using var root = CreateRoot(library.Path);
        using var block = root.BlockAutoCheck();
        var group = Add<AddonGroup>(root, "group");
        var addon = Add<LocalVpkAddon>(root, "mod");
        string contentName = OperatingSystem.IsWindows() ? "MOD.VPK" : addon.FileName;
        string content = Path.Join(library.Path, contentName);
        File.WriteAllText(content, "content");
        File.WriteAllText(Path.Join(library.Path, "mod.png"), "image");
        File.WriteAllText(Path.Join(library.Path, "mod.txt"), "text");
        var linked = addon.EnumerateLinkedFiles().Where(p => p != content).ToArray();
        Assert.Equal(2, linked.Length);
        string target = move ? Path.Join(group.FullFilePath, "mod") : Path.Join(library.Path, "renamed");
        string collision = target + Path.GetExtension(linked[^1]);
        File.WriteAllText(collision, "existing");

        void Change()
        {
            if (move) addon.MoveTo(group);
            else addon.Name = "renamed";
        }

        Assert.ThrowsAny<IOException>(Change);
        Assert.Equal("mod", addon.Name);
        Assert.Null(addon.Group);
        Assert.Same(addon, root.TryGetNodeByName("mod"));
        Assert.Empty(group.Children);
        Assert.Null(root.TryGetNodeByName("renamed"));
        Assert.Equal("content", File.ReadAllText(addon.FullFilePath));
        Assert.Contains(content, Directory.EnumerateFiles(library.Path));
        Assert.Equal("image", File.ReadAllText(Path.Join(library.Path, "mod.png")));
        Assert.Equal("text", File.ReadAllText(Path.Join(library.Path, "mod.txt")));
        Assert.Equal("existing", File.ReadAllText(collision));
        Assert.False(File.Exists(target + ".vpk"));
        Assert.False(File.Exists(target + Path.GetExtension(linked[0])));

        File.Delete(collision);
        Change();
        Assert.Equal("content", File.ReadAllText(target + ".vpk"));
        Assert.Equal("image", File.ReadAllText(target + ".png"));
        Assert.Equal("text", File.ReadAllText(target + ".txt"));
    }

    [Fact]
    public async Task LinkedFileStemUsesPlatformComparisonAcrossMoveAndRename()
    {
        using var library = new TempDirectory();
        await using var root = CreateRoot(library.Path);
        using var block = root.BlockAutoCheck();
        var group = Add<AddonGroup>(root, "group");
        var addon = Add<LocalVpkAddon>(root, "mod");
        var sidecar = Path.Join(library.Path, "MOD.PNG");
        File.WriteAllText(sidecar, "cover");
        File.WriteAllText(addon.FullFilePath, "content");
        addon.MoveTo(group);
        Assert.Equal(OperatingSystem.IsWindows(), File.Exists(Path.Join(group.FullFilePath, "MOD.PNG")));
        addon.Name = "new";
        Assert.Equal("content", File.ReadAllText(addon.FullFilePath));
        Assert.Equal("cover", File.ReadAllText(OperatingSystem.IsWindows() ? Path.Join(group.FullFilePath, "new.PNG") : sidecar));
    }

    private static LocalVpkAddon CreateVpk(AddonRoot root, string name, string entry, AddonGroup? parent = null)
    {
        var addon = Add<LocalVpkAddon>(root, name, parent);
        addon.IsEnabled = true;
        using var package = new Package();
        package.AddFile(entry, new byte[16]);
        package.Write(addon.FullFilePath);
        return addon;
    }

    [Fact]
    public async Task VpkPathsAndPerAddonIgnoreRulesAreCaseInsensitive()
    {
        using var library = new TempDirectory();
        await using var root = CreateRoot(library.Path);
        using var block = root.BlockAutoCheck();
        var a = CreateVpk(root, "a", "scripts/Shared.txt");
        var b = CreateVpk(root, "b", "Scripts/shared.txt");
        var c = CreateVpk(root, "c", "SCRIPTS/SHARED.txt");
        var result = await root.CheckVpkAddonConflictsAsync();
        Assert.Single(result.ConflictingFiles);
        Assert.Equal(3, result.GetConflictingAddons("sCripts/ShaRed.TXT").Count());
        Assert.Single(result.GetConflictingFiles(a, c));

        a.AddConflictIgnoringFile("SCRIPTS/shared.TXT");
        Assert.True(AddonConflictUtils.CreateSnapshot(root.Nodes).Items.Single(item => item.Addon == a)
            .IgnoredFiles.Contains("scripts/SHARED.txt"));
        b.AddConflictIgnoringFile("scripts/SHARED.TXT");
        Assert.False((await root.CheckVpkAddonConflictsAsync()).HasConflict);
        Assert.Empty(c.ConflictingFilesWithAddonIds);
    }

    private sealed class Settings : IAddonRootParentSettings
    {
        public bool IsAutoUpdateWorkshopItem => false;
        public bool IsAutoDownloadOnCheck => false;
        public string SteamApiKey => "";
        public required VpkAddonConflictCheckSettings VpkAddonConflictCheckSettings { get; set; }
    }

    private sealed class PausedRules : IVpkAddonConflictIgnoringFileSet, IDisposable
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ManualResetEventSlim Resume { get; } = new();

        public bool ShouldIgnore(string file)
        {
            Entered.TrySetResult();
            if (!Resume.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            return false;
        }

        public void Dispose() => Resume.Dispose();
    }

    [Theory]
    [InlineData("priority")]
    [InlineData("hierarchy")]
    [InlineData("move")]
    [InlineData("remove")]
    [InlineData("ignore-addon")]
    [InlineData("ignore-file")]
    [InlineData("ignore-global")]
    [InlineData("add")]
    [InlineData("cancel")]
    [InlineData("dispose")]
    public async Task ConflictChangesDuringScanDiscardStaleResultsAndCoalesce(string change)
    {
        using var library = new TempDirectory();
        await using var root = CreateRoot(library.Path);
        using var block = root.BlockAutoCheck();
        using var rules = new PausedRules();
        var settings = new Settings { VpkAddonConflictCheckSettings = new() { IgnoringFileSet = rules } };
        root.ParentSettings = settings;
        var group = Add<AddonGroup>(root, "group");
        group.IsEnabled = true;
        var disabled = Add<AddonGroup>(root, "disabled");
        const string entry = "scripts/common.txt";
        var a = CreateVpk(root, "a", entry);
        var b = CreateVpk(root, "b", entry, group);
        if (change == "add") b.IsEnabled = false;

        int scans = 0, problems = 0;
        root.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(root.CheckVpkAddonConflictsTask) && root.CheckVpkAddonConflictsTask != null)
                scans++;
        };
        root.ProblemProduced += problem =>
        {
            if (problem is VpkAddonConflictProblem) problems++;
        };

        var scan = root.CheckVpkAddonConflictsAsync();
        try
        {
            await rules.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Same(scan, root.CheckVpkAddonConflictsAsync());
            switch (change)
            {
                case "priority": b.Priority = 1; b.Priority = 2; break;
                case "hierarchy": group.IsEnabled = false; break;
                case "move": b.MoveTo(disabled); break;
                case "remove": await b.DestroyAsync(); break;
                case "ignore-addon": b.IsConflictCheckIgnored = true; break;
                case "ignore-file": b.AddConflictIgnoringFile(entry); break;
                case "ignore-global":
                    settings.VpkAddonConflictCheckSettings = new() { IgnoringFileSet = new VpkConflictIgnoreRules([entry]) };
                    break;
                case "add": CreateVpk(root, "c", entry); break;
                case "cancel": a.IsEnabled = false; root.CancelCheckVpkConflicts(); break;
                case "dispose": a.IsEnabled = false; await root.DisposeAsync(); break;
            }
        }
        finally
        {
            rules.Resume.Set();
        }

        if (change is "cancel" or "dispose")
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scan.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(1, scans);
        }
        else
        {
            var result = await scan.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(2, scans);
            Assert.Equal(change == "add", result.HasConflict);
            Assert.Equal(change == "add", a.ConflictingFilesWithAddonIds.Any());
        }
        Assert.Equal(change == "add" ? 2 : 0, problems);
        Assert.Null(root.CheckVpkAddonConflictsTask);
    }

    private sealed class InvalidDuringRegistration : IValidity, INotifyPropertyChanged
    {
        private int _reads;
        public bool IsValid => ++_reads == 1;
        public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
    }

    [Fact]
    public async Task ResetSkipsInvalidReferencesAndHandlesSynchronousInvalidation()
    {
        using var library = new TempDirectory();
        await using var root = CreateRoot(library.Path);
        using var block = root.BlockAutoCheck();
        var invalid = Add<RefAddonNode>(root, "invalid");
        var valid = Add<RefAddonNode>(root, "valid");
        await invalid.DestroyAsync();
        using var refs = new ObservableValidRefCollection<AddonNode>();
        refs.Reset([invalid, valid, invalid, valid]);
        Assert.Equal([valid, valid], refs);
        Assert.DoesNotContain(invalid, refs);
        await valid.DestroyAsync();
        Assert.Empty(refs);
        using var synchronous = new ObservableValidRefCollection<InvalidDuringRegistration>();
        var item = new InvalidDuringRegistration();
        synchronous.Reset([item]);
        Assert.Empty(synchronous);
        Assert.DoesNotContain(item, synchronous);
    }

    [Theory]
    [InlineData(AddonGroupEnableStrategy.All)]
    [InlineData(AddonGroupEnableStrategy.Single)]
    public async Task StrategyGuardRecoversAfterChildNotificationThrows(AddonGroupEnableStrategy strategy)
    {
        using var library = new TempDirectory();
        await using var root = CreateRoot(library.Path);
        using var block = root.BlockAutoCheck();
        var group = Add<AddonGroup>(root, "group");
        var a = Add<LocalVpkAddon>(root, "a", group);
        var b = Add<LocalVpkAddon>(root, "b", group);
        group.EnableStrategy = strategy;
        if (strategy == AddonGroupEnableStrategy.Single) a.IsEnabled = true;
        a.PropertyChanged += Fail;
        if (strategy == AddonGroupEnableStrategy.All)
            Assert.Throws<InvalidOperationException>(() => group.IsEnabled = true);
        else
            Assert.Throws<InvalidOperationException>(() => b.IsEnabled = true);
        a.PropertyChanged -= Fail;

        a.IsEnabled = strategy == AddonGroupEnableStrategy.Single;
        Assert.False(b.IsEnabled);
        Assert.False(group.IsEnabled);

        static void Fail(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(AddonNode.IsEnabled)) throw new InvalidOperationException("observer");
        }
    }

    [Fact]
    public async Task FlattenSearchPreservesBreadthFirstOrderAcrossGroups()
    {
        using var library = new TempDirectory();
        await using var root = CreateRoot(library.Path);
        using var block = root.BlockAutoCheck();
        var g1 = Add<AddonGroup>(root, "g1");
        var top = Add<LocalVpkAddon>(root, "top");
        var g2 = Add<AddonGroup>(root, "g2");
        var nested = Add<AddonGroup>(root, "nested", g1);
        var deep = Add<LocalVpkAddon>(root, "deep", nested);
        var first = Add<LocalVpkAddon>(root, "one", g1);
        var second = Add<RefAddonNode>(root, "two", g2);
        var matches = new List<AddonNode>();
        await AddonNodeSearchUtils.SearchAsync(root.Nodes, "", new() { IsFlatten = true }, matches.Add, default);
        Assert.Equal([top, first, second, deep], matches);
    }

    [Fact]
    public async Task RegexTimeoutSkipsPathologicalNameAndContinuesMatching()
    {
        using var library = new TempDirectory();
        await using var root = CreateRoot(library.Path);
        using var block = root.BlockAutoCheck();
        Add<LocalVpkAddon>(root, new string('a', 64) + "!");
        var good = Add<LocalVpkAddon>(root, "aaa");
        var matches = new List<AddonNode>();
        await AddonNodeSearchUtils.SearchAsync(root.Nodes, "^(a+)+$", new() { IsRegex = true }, matches.Add, default)
            .WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Same(good, Assert.Single(matches));
    }
}
