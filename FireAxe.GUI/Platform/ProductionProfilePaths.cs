namespace FireAxe.AwAUIApp.Platform;

// Resolving the profile must not create any files before the instance mutex and migration.
internal sealed class ProductionProfilePaths(string? directory = null) : IAppProfilePaths
{
    public bool IsSandbox => false;
    public string RootDirectory { get; } = directory == null ? App.GetDocumentDirectoryPath()
        : Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
    public string SettingsDirectory => RootDirectory;
    public string LogsDirectory => Path.Join(SettingsDirectory, "Logs");
    public string WindowPlacementDirectory => Path.Join(SettingsDirectory, "WindowPlacement");
    public string CacheDirectory { get; } = directory == null
        ? Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), App.DocumentDirectoryName, "Cache")
        : Path.Join(Path.GetFullPath(directory), "Cache");
    public string LibrariesDirectory => SettingsDirectory;
}
