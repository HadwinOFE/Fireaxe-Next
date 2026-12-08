using Xunit;

namespace FireAxe.Core.Tests;

// B0 pilot: CheckFiles scan/apply split + dependency-check apply point.
public class CheckFilesScanApplyTests
{
    private static AddonRoot CreateRoot(string dir) => new()
    {
        TaskScheduler = TaskScheduler.Default,
        HttpClient = new HttpClient(new StubHttpMessageHandler()),
        DownloadService = new FakeDownloadService(),
        DirectoryPath = dir,
    };

    [Fact]
    public async Task Check_LocalVpk_AppliesFileSizeAndMissingProblem()
    {
        using var temp = new TempDirectory();
        var root = CreateRoot(temp.Path);
        using (root.BlockAutoCheck())
        {
            var local = AddonNode.Create<LocalVpkAddon>(root);
            local.Name = "LocalMod";
            Directory.CreateDirectory(Path.GetDirectoryName(local.FullFilePath)!);
            await File.WriteAllBytesAsync(local.FullFilePath, new byte[123]);

            local.Check();
            Assert.NotNull(local.CheckTask);
            await local.CheckTask;

            Assert.Equal(123, local.FileSize);
            Assert.DoesNotContain(local.Problems, p => p is AddonFileMissingProblem);

            File.Delete(local.FullFilePath);
            local.Check();
            Assert.NotNull(local.CheckTask);
            await local.CheckTask;

            Assert.Null(local.FileSize);
            Assert.Contains(local.Problems, p => p is AddonFileMissingProblem);
        }
        await root.DisposeAsync();
    }

    [Fact]
    public async Task Check_GroupDirectory_MissingThenPresent()
    {
        using var temp = new TempDirectory();
        var root = CreateRoot(temp.Path);
        using (root.BlockAutoCheck())
        {
            var group = AddonNode.Create<AddonGroup>(root);
            group.Name = "MyGroup";

            group.Check();
            Assert.NotNull(group.CheckTask);
            await group.CheckTask;
            Assert.Contains(group.Problems, p => p is AddonFileMissingProblem);

            Directory.CreateDirectory(group.FullFilePath);
            group.Check();
            Assert.NotNull(group.CheckTask);
            await group.CheckTask;
            Assert.DoesNotContain(group.Problems, p => p is AddonFileMissingProblem);
        }
        await root.DisposeAsync();
    }

    [Fact]
    public async Task CheckDependencies_AppliesAndClearsProblem()
    {
        using var temp = new TempDirectory();
        var root = CreateRoot(temp.Path);
        using (root.BlockAutoCheck())
        {
            var dependency = AddonNode.Create<LocalVpkAddon>(root);
            dependency.Name = "Dependency";
            var main = AddonNode.Create<LocalVpkAddon>(root);
            main.Name = "Main";
            main.IsEnabled = true;
            Assert.True(main.AddDependentAddon(dependency.Id));

            main.CheckDependencies();
            Assert.Contains(main.Problems, p => p is AddonDependencyProblem);

            dependency.IsEnabled = true;
            main.CheckDependencies();
            Assert.DoesNotContain(main.Problems, p => p is AddonDependencyProblem);
        }
        await root.DisposeAsync();
    }
}
