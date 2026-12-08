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
    public async Task Check_GroupDirectory_TypeMismatchThenPresent()
    {
        using var temp = new TempDirectory();
        var root = CreateRoot(temp.Path);
        using (root.BlockAutoCheck())
        {
            var group = AddonNode.Create<AddonGroup>(root);
            group.Name = "MyGroup";

            // AddonGroup.OnCheck auto-creates a missing directory, so a plain
            // missing directory never produces a problem. A regular file at
            // the group path cannot be auto-created over and must surface as
            // a ShouldBeDirectory mismatch via the scan/apply path.
            await File.WriteAllBytesAsync(group.FullFilePath, new byte[1]);
            group.Check();
            Assert.NotNull(group.CheckTask);
            await group.CheckTask;
            Assert.Contains(group.Problems, p => p is AddonFileMissingProblem
            {
                FileTypeMismatch: AddonFileTypeMismatch.ShouldBeDirectory
            });

            File.Delete(group.FullFilePath);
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
            // AddonDependencyProblem auto-fixes by enabling dependencies, so a
            // plain disabled dependency never leaves a problem behind. Put the
            // dependency in a disabled group: auto-fix sets IsEnabled but it
            // stays disabled in hierarchy, so the problem must be applied.
            var group = AddonNode.Create<AddonGroup>(root);
            group.Name = "Deps";
            var dependency = AddonNode.Create<LocalVpkAddon>(root, group);
            dependency.Name = "Dependency";
            var main = AddonNode.Create<LocalVpkAddon>(root);
            main.Name = "Main";
            main.IsEnabled = true;
            Assert.True(main.AddDependentAddon(dependency.Id));

            main.CheckDependencies();
            Assert.Contains(main.Problems, p => p is AddonDependencyProblem);

            group.IsEnabled = true;
            main.CheckDependencies();
            Assert.DoesNotContain(main.Problems, p => p is AddonDependencyProblem);
        }
        await root.DisposeAsync();
    }
}
