extern alias Gui;

using Newtonsoft.Json;
using SteamDatabase.ValvePak;
using System.Reflection;
using Xunit;
using AppSettings = Gui::FireAxe.AppSettings;

namespace FireAxe.Core.Tests;

public class VpkConflictIgnoreAndResolutionTests
{
    [Theory]
    [InlineData(@" ./\Materials\hud.vtf ", "MATERIALS/hud.vtf", true)]
    [InlineData("materials/hud.vtf", "materials/hud.vtf.bak", false)]
    [InlineData("scripts/talker/", "scripts/talker/a/b.txt", true)]
    [InlineData("scripts/talker/*", "scripts/talker/a/b.txt", true)]
    [InlineData("scripts/talker/**", "scripts/talker/b.txt", true)]
    [InlineData("scripts/talker/", "scripts/talker2/a.txt", false)]
    [InlineData("*.bik", @"Media\INTRO.BIK", true)]
    [InlineData("sound/player/*/death_*.wav", "sound/player/a/death_1.wav", true)]
    [InlineData("**/*.vmt", "glass.vmt", true)]
    [InlineData("**/*.vmt", "a/b/glass.vmt", true)]
    [InlineData("models/**/a?.mdl", "models/a1.mdl", true)]
    [InlineData("models/**/a?.mdl", "models/aa/b/a1.mdl", true)]
    [InlineData("models/**/a?.mdl", "models/ba1.mdl", false)]
    [InlineData("*.bik", "movies/a.bik.bak", false)]
    [InlineData("models/survivors/*", "models/survivors/a/b.mdl", true)]
    [InlineData("*", "a/b", true)]
    [InlineData("a?c", "abc", true)]
    [InlineData("a?c", "a/c", false)]
    [InlineData("a?c", "abbc", false)]
    [InlineData(" # *", "# *", false)]
    [InlineData(" ", "", false)]
    public void Rules(string rule, string path, bool expected) =>
        Assert.Equal(expected, new VpkConflictIgnoreRules([rule]).ShouldIgnore(path));

    private static AppSettings OpenSettings(string directory) =>
        (AppSettings)Activator.CreateInstance(typeof(AppSettings), BindingFlags.NonPublic | BindingFlags.Instance,
            null, [directory, null], null)!;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ImportOnce(bool existing)
    {
        using var temp = new TempDirectory();
        var settings = Path.Join(temp.Path, AppSettings.SettingsFileName);
        if (existing) File.WriteAllText(settings, """{"CustomVpkConflictIgnoreRules":["a/b","*.bik"]}""");
        var dir = Directory.CreateDirectory(Path.Join(temp.Path, AppSettings.CustomVpkAddonConflictIgnoringFilesDirectoryName));
        var path = Path.Join(dir.FullName, "rules.TXT");
        const string original = " A\\B \n# note\na/b\n./models/\n";
        File.WriteAllText(path, original);
        File.WriteAllText(Path.Join(dir.FullName, "README.txt"), "*");
        using (var first = OpenSettings(temp.Path))
        {
            Assert.True(first.HasMigratedLegacyConflictIgnoreFiles);
            Assert.True(first.RequestSave);
            Assert.Equal(existing ? 3 : 2, first.CustomVpkConflictIgnoreRules.Count);
            Assert.Contains("models/", first.CustomVpkConflictIgnoreRules);
            Assert.DoesNotContain("*", first.CustomVpkConflictIgnoreRules);
            first.CustomVpkConflictIgnoreRules = ["saved"];
            Assert.True(first.TrySave());
        }
        Assert.Equal(original, File.ReadAllText(path));
        using var second = OpenSettings(temp.Path);
        Assert.True(second.HasMigratedLegacyConflictIgnoreFiles);
        Assert.Equal(["saved"], second.CustomVpkConflictIgnoreRules);
    }

    [Fact]
    public void ReadFailureProtectsSettings()
    {
        using var temp = new TempDirectory();
        var path = Path.Join(temp.Path, AppSettings.SettingsFileName);
        File.WriteAllText(path, "{}");
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        using (var settings = OpenSettings(temp.Path))
        {
            Assert.False(settings.CanSave);
            Assert.False(settings.HasMigratedLegacyConflictIgnoreFiles);
            Assert.False(settings.TrySave());
            Assert.Null(settings.CaptureAsyncSaveAction());
        }
        Assert.Equal("{}", File.ReadAllText(path));
    }

    private static AddonRoot CreateRoot(string path) => new()
    {
        DirectoryPath = path,
        TaskScheduler = TaskScheduler.Default,
        HttpClient = new HttpClient(new StubHttpMessageHandler()),
        DownloadService = new FakeDownloadService()
    };

    private static void Write(string file)
    {
        using var package = new Package();
        package.AddFile("scripts/shared.txt", new byte[16]);
        package.Write(file);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task ResolveEffectiveEntries(bool referenced, bool prefer)
    {
        using var temp = new TempDirectory();
        await using var root = CreateRoot(temp.Path);
        using var block = root.BlockAutoCheck();
        var group = AddonNode.Create<AddonGroup>(root);
        group.Name = "group";
        group.Priority = 10;
        group.IsEnabled = true;
        Directory.CreateDirectory(group.FullFilePath);
        var source = AddonNode.Create<LocalVpkAddon>(root, referenced ? null : group);
        source.Name = "source";
        source.IsEnabled = !referenced;
        source.Priority = -3;
        var other = AddonNode.Create<LocalVpkAddon>(root);
        other.Name = "other";
        other.IsEnabled = true;
        other.Priority = 7;
        Write(source.VpkFilePath!);
        Write(other.VpkFilePath!);

        RefAddonNode Reference(int priority)
        {
            var node = AddonNode.Create<RefAddonNode>(root, group);
            node.SourceAddonId = source.Id;
            node.Priority = priority;
            node.IsEnabled = true;
            return node;
        }
        var lower = Reference(-8);
        AddonNode[] expected = referenced ? [Reference(-3), Reference(-3)] : [source];
        var result = await root.CheckVpkAddonConflictsAsync();
        Assert.True(result.HasConflict);
        Assert.Contains(other, result.GetConflictingAddons(source));
        Assert.Equal(7, result.GetEffectivePriority(source));
        Assert.Equal(expected, result.GetEffectiveEntries(source));
        Assert.True(prefer ? result.TryPrioritize(source) : result.TryDisable(source));
        Assert.All(expected, entry =>
        {
            Assert.Equal(prefer, entry.IsEnabled);
            Assert.Equal(prefer ? 8 : 7, entry.PriorityInHierarchy);
        });
        Assert.True(lower.IsEnabled);
        Assert.Equal(-8, lower.Priority);
        if (referenced)
        {
            Assert.False(source.IsEnabled);
            Assert.Equal(-3, source.Priority);
        }
        Assert.False((await AddonConflictUtils.CheckVpkConflictsAsync(root.Nodes)).HasConflict);
        source.AddConflictIgnoringFile("old.txt");
        source.ConvertFileIgnoresToAddonIgnore();
        Assert.Empty(source.ConflictIgnoringFiles);
        Assert.Empty(source.ConflictingAddonIdsWithFiles);
        Assert.DoesNotContain(source.Problems, p => p is VpkAddonConflictProblem);
        Assert.True(source.IsConflictCheckIgnored);
        Assert.Equal(other, Assert.Single(AddonConflictUtils.CreateSnapshot(root.Nodes).Items).Addon);
        Assert.Null(typeof(AddonGroup).GetProperty(nameof(source.IsConflictCheckIgnored)));
    }

    [Fact]
    public async Task PreferAboveOtherConflictingGroupsWithoutOverflow()
    {
        using var temp = new TempDirectory();
        await using var root = CreateRoot(temp.Path);
        using var block = root.BlockAutoCheck();
        LocalVpkAddon Add(string name, int priority)
        {
            var addon = AddonNode.Create<LocalVpkAddon>(root);
            addon.Name = name;
            addon.IsEnabled = true;
            addon.Priority = priority;
            Write(addon.VpkFilePath!);
            return addon;
        }

        var chosen = Add("chosen", -5);
        var peer = Add("peer", -5);
        var high = Add("high", 12);
        var other = Add("other", 12);
        var result = await AddonConflictUtils.CheckVpkConflictsAsync(root.Nodes);
        Assert.Equal(peer, Assert.Single(result.GetConflictingAddons(chosen)));
        Assert.True(result.TryPrioritize(chosen));
        Assert.Equal(13, chosen.Priority);
        Assert.False(result.TryDisable(chosen));
        chosen.Priority = -5;
        high.Priority = other.Priority = int.MaxValue;
        result = await AddonConflictUtils.CheckVpkConflictsAsync(root.Nodes);
        Assert.False(result.TryPrioritize(chosen));
        Assert.Equal(-5, chosen.Priority);
    }

    [Fact]
    public async Task WorkshopAndSavePreserveIgnores()
    {
        Assert.False(JsonConvert.DeserializeObject<LocalVpkAddonSave>("{}")!.IsConflictCheckIgnored);
        using var temp = new TempDirectory();
        await using var root = CreateRoot(temp.Path);
        using var block = root.BlockAutoCheck();
        var workshop = AddonNode.Create<WorkshopVpkAddon>(root);
        workshop.Name = "workshop";
        workshop.PublishedFileId = 42;
        workshop.IsConflictCheckIgnored = true;
        workshop.AddConflictIgnoringFile("old.txt");
        Directory.CreateDirectory(workshop.FullFilePath);
        Write(Path.Join(workshop.FullFilePath, "mod.vpk"));
        File.WriteAllText(Path.Join(workshop.FullFilePath, WorkshopVpkAddon.MetaInfoFileName),
            """{"PublishedFileId":42,"CurrentFile":"mod.vpk","TimeUpdated":100}""");
        var conversion = await workshop.ConvertToLocalAsync();
        Assert.True(conversion.IsSucceeded);
        Assert.True(conversion.Addon!.IsConflictCheckIgnored);
        Assert.Contains("old.txt", conversion.Addon.ConflictIgnoringFiles);
        var json = JsonConvert.SerializeObject(conversion.Addon.CreateSave());
        Assert.True(JsonConvert.DeserializeObject<LocalVpkAddonSave>(json)!.IsConflictCheckIgnored);
    }
}
