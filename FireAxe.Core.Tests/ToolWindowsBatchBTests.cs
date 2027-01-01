extern alias Gui;

using Gui::FireAxe.AwAUIApp.Platform;
using Gui::FireAxe.AwAUIApp.Services;
using Gui::FireAxe.AwAUIApp.Views;
using SortMethod = Gui::FireAxe.AwAUIApp.Views.FileCleanerSortMethod;
using Xunit;

namespace FireAxe.Core.Tests;

public sealed class ToolWindowsBatchBTests
{
    private static LibraryTools Tools(LibrarySession session, ThumbnailCacheService thumbs)
    {
        var state = new AppState();
        return new(session, state, thumbs, _ => { }, new ToolWindowManager(state, null, session.Profile));
    }

    [Fact]
    public void FileCleanerSortsCachedMetadataAndKeepsScansAndRetentionInSync()
    {
        using var temp = new TempDirectory();
        using var config = new TempDirectory();
        using var session = LibrarySession.OpenProduction(new ProductionProfilePaths(config.Path), temp.Path);
        using var thumbs = new ThumbnailCacheService();
        using var cleaner = new FileCleanerWindow(Tools(session, thumbs));
        bool stage(string path) => cleaner.TryAddStagedItem(path);
        var time = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        void StageFile(string name, int size, int day)
        {
            string path = Path.Join(temp.Path, name);
            File.WriteAllBytes(path, new byte[size]);
            File.SetLastWriteTimeUtc(path, time.AddDays(day));
            Assert.True(stage(path));
        }
        void AssertOrder(params string[] paths) => Assert.Equal(paths, cleaner.StagedItems.Select(item => item.RelativePath));

        StageFile("delta", 2, 0);
        StageFile("Bravo", 4, 1);
        StageFile("alpha", 2, 1);
        Directory.CreateDirectory(Path.Join(temp.Path, "Echo")).LastWriteTimeUtc = time.AddDays(3);
        Assert.Equal(1, cleaner.FindEmptyDirectories());
        Assert.True(stage(Path.Join(temp.Path, "charlie")));
        Assert.Equal(SortMethod.FileSize, cleaner.SortMethod);
        Assert.False(cleaner.IsAscendingOrder);
        AssertOrder("Bravo", "alpha", "delta", "charlie", "Echo");
        Assert.Null(cleaner.StagedItems[^1].FileSize);
        Assert.Equal(time.AddDays(3), cleaner.StagedItems[^1].LastWriteTime);
        Assert.Null(cleaner.StagedItems[^2].LastWriteTime);
        Assert.Equal(8, cleaner.TotalFileSize);
        cleaner.IsAscendingOrder = !cleaner.IsAscendingOrder;
        AssertOrder("alpha", "delta", "Bravo", "charlie", "Echo");

        cleaner.SortMethod = SortMethod.RelativePath;
        AssertOrder("alpha", "Bravo", "charlie", "delta", "Echo");
        cleaner.IsAscendingOrder = false;
        AssertOrder("Echo", "delta", "charlie", "Bravo", "alpha");

        File.SetLastWriteTimeUtc(Path.Join(temp.Path, "delta"), time.AddDays(5));
        cleaner.SortMethod = SortMethod.LastWriteTime;
        AssertOrder("Echo", "alpha", "Bravo", "delta", "charlie");
        cleaner.IsAscendingOrder = true;
        AssertOrder("delta", "alpha", "Bravo", "Echo", "charlie");
        Directory.CreateDirectory(Path.Join(temp.Path, "foxtrot")).LastWriteTimeUtc = time.AddDays(2);
        Assert.Equal(1, cleaner.FindEmptyDirectories());
        Assert.Equal(0, cleaner.FindEmptyDirectories());
        AssertOrder("delta", "alpha", "Bravo", "foxtrot", "Echo", "charlie");
        Assert.Equal(8, cleaner.TotalFileSize);
        cleaner.Retain(cleaner.StagedItems[2]);
        AssertOrder("delta", "alpha", "foxtrot", "Echo", "charlie");
        Assert.Equal(4, cleaner.TotalFileSize);
        cleaner.RetainAll();
        Assert.Empty(cleaner.StagedItems);
        Assert.Equal(0, cleaner.TotalFileSize);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AutoSetterKeepsWorkshopPartSeparatorAndWaitsForApply(bool forceWorkshopTitle)
    {
        using var temp = new TempDirectory();
        var response = Fixtures.DetailsJson("""
            "publishedfileid":"575658578","result":1,"consumer_app_id":550,"title":"Dark Wood (Extended) Part 1/5",
            "file_url":"https://example.invalid/mod.vpk","time_updated":1724057952,"file_size":205369631
            """);
        using var session = LibrarySession.OpenSandbox(new SandboxProfilePaths(temp.Path), 0,
            new StubHttpMessageHandler().Map(Fixtures.LegacyFragment, System.Net.HttpStatusCode.OK, response));
        using var thumbs = new ThumbnailCacheService();
        var root = session.Library;
        using var block = root.BlockAutoCheck();
        var addon = AddonNode.Create<WorkshopVpkAddon>(root);
        addon.Name = "Dark Wood (Extended) Part 15";
        addon.PublishedFileId = 575658578;
        var details = await addon.GetPublishedFileDetailsAllowCacheAsync();

        using var setter = new AddonNameAutoSetterWindow(Tools(session, thumbs)) { ForceWorkshop = forceWorkshopTitle };
        setter.AddTargets([addon]);
        await setter.StartAsync();
        var job = Assert.Single(setter.Jobs);
        Assert.Equal("Dark Wood (Extended) Part 1-5", job.Target);
        Assert.Equal("Dark Wood (Extended) Part 15", addon.Name);
        Assert.Equal(0, setter.Apply([job]));
        Assert.True(job.Applied);
        Assert.Equal("Dark Wood (Extended) Part 1-5", addon.Name);
        Assert.Equal("Dark Wood (Extended) Part 1/5", details?.Title);
    }

}
