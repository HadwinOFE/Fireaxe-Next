using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Services;
using Xunit;

namespace FireAxe.AwAUIApp.Tests;

public sealed class SandboxTests
{
    [Fact]
    public void ProfileSubdirectoriesAreIsolatedAndReusable()
    {
        using var fixture = new TestProfile();
        IAppProfilePaths paths = fixture.Paths;
        var directories = new[]
        {
            paths.SettingsDirectory, paths.LogsDirectory, paths.CacheDirectory,
            paths.WindowPlacementDirectory, paths.LibrariesDirectory
        };
        Assert.Distinct(directories);
        Assert.All(directories, directory =>
        {
            Assert.True(Directory.Exists(directory));
            Assert.Equal(paths.RootDirectory, Directory.GetParent(directory)?.FullName);
        });
        var reopened = new SandboxProfilePaths(paths.RootDirectory);
        Assert.Equal(paths.WindowPlacementDirectory, reopened.WindowPlacementDirectory);
    }

    [Fact]
    public void AnUnmarkedDirectoryIsNeverAdoptedOrOverwritten()
    {
        using var fixture = new TestProfile();
        var path = Directory.CreateDirectory(Path.Combine(fixture.Paths.RootDirectory, "foreign")).FullName;
        var sentinel = Path.Combine(path, "keep.txt");
        File.WriteAllText(sentinel, "untouched");
        Assert.Throws<IOException>(() => new SandboxProfilePaths(path));
        Assert.Equal(sentinel, Assert.Single(Directory.GetFileSystemEntries(path)));
        Assert.Equal("untouched", File.ReadAllText(sentinel));
    }

    [Fact]
    public void DropsMustStayInsideTheProfileEvenAfterPathNormalization()
    {
        using var fixture = new TestProfile();
        var root = fixture.Paths.RootDirectory;
        var safe = Path.Combine(root, "example.vpk");
        File.WriteAllText(safe, "synthetic");
        Assert.Equal(safe, SandboxProfilePaths.CheckImportPath(root, safe));
        Assert.Throws<IOException>(() => SandboxProfilePaths.CheckImportPath(root, Path.Combine(root, "..", "outside.vpk")));
        Assert.Throws<IOException>(() => SandboxProfilePaths.CheckImportPath(root, root + "-other/file.vpk"));
    }

    [Fact]
    public void OnlySyntheticSiblingsOfTheSameSandboxMayOpen()
    {
        using var fixture = new TestProfile();
        using var other = new TestProfile();
        using var session = LibrarySession.OpenSandbox(fixture.Paths, 50);
        Assert.Equal(50, session.Library.Nodes.OfType<AddonGroup>().Sum(g => g.Children.Count));
        Assert.StartsWith(fixture.Paths.LibrariesDirectory, session.Library.DirectoryPath);
        Assert.StartsWith(session.Library.DirectoryPath, session.GamePath);
        using var foreign = LibrarySession.OpenSandbox(other.Paths, 50);
        Assert.Throws<IOException>(() => session.OpenSibling(foreign.Library.DirectoryPath));
        Assert.Throws<IOException>(() => new SandboxProfilePaths(session.Library.DirectoryPath));

        string secondPath;
        using (var second = LibrarySession.OpenSandbox(fixture.Paths, 7)) secondPath = second.Library.DirectoryPath;
        using var reopened = session.OpenSibling(secondPath);
        Assert.Equal(7, reopened.Library.Nodes.OfType<AddonGroup>().Sum(g => g.Children.Count));
    }
}
