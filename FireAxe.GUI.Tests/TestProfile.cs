using FireAxe.AwAUIApp.Platform;

namespace FireAxe.AwAUIApp.Tests;

internal sealed class TestProfile : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("FireAxeAwAUISandbox-test-");
    public SandboxProfilePaths Paths => field ??= new SandboxProfilePaths(_directory.FullName);

    public void Dispose()
    {
        // Only the freshly allocated test fixture is owned by this test.
        if (_directory.Parent?.FullName == Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()))
            && _directory.Name.StartsWith("FireAxeAwAUISandbox-test-", StringComparison.Ordinal))
            _directory.Delete(recursive: true);
    }
}
