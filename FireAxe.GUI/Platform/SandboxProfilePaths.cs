namespace FireAxe.AwAUIApp.Platform;

internal sealed class SandboxProfilePaths : IAppProfilePaths
{
    private const string Marker = ".fireaxe-awaui-sandbox";
    private const string Format = "FireAxeAwAUISandbox-v1";

    public bool IsSandbox => true;
    public string RootDirectory { get; }
    public string SettingsDirectory { get; }
    public string LogsDirectory { get; }
    public string CacheDirectory { get; }
    public string WindowPlacementDirectory { get; }
    public string LibrariesDirectory { get; }

    public SandboxProfilePaths(string? dataDir = null)
    {
        dataDir ??= Path.Combine(Path.GetTempPath(), "FireAxeAwAUISandbox", "default");
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDir);
        RootDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataDir));
        var root = new DirectoryInfo(RootDirectory);
        if (root.Parent is null || RootDirectory.StartsWith(@"\\", StringComparison.Ordinal)
            || (RootDirectory + "\\").Contains(@"\Documents\FireAxe Next\", StringComparison.OrdinalIgnoreCase)
            || RootDirectory.Split(Path.DirectorySeparatorChar).Any(name =>
                name.Equals("left4dead2", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Left 4 Dead 2", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Choose a local sandbox directory.", nameof(dataDir));

        // Check from the volume down before creating anything through a junction.
        CheckAncestors(root);
        root.Create();
        var marker = Path.Combine(RootDirectory, Marker);
        if (root.EnumerateFileSystemInfos().Any())
        {
            if (!File.Exists(marker)) throw new IOException("Refusing to use an unmarked non-empty directory.");
            RejectLink(marker);
            if (File.ReadAllText(marker) != Format) throw new IOException("Unrecognized sandbox profile.");
        }
        else
        {
            using var writer = new StreamWriter(new FileStream(marker, FileMode.CreateNew, FileAccess.Write));
            writer.Write(Format);
        }

        SettingsDirectory = Create("settings");
        LogsDirectory = Create("logs");
        CacheDirectory = Create("cache");
        WindowPlacementDirectory = Create("window-placement");
        LibrariesDirectory = Create("libraries");
    }

    private string Create(string name)
    {
        var path = Path.Combine(RootDirectory, name);
        if (Directory.Exists(path)) RejectLink(path);
        return Directory.CreateDirectory(path).FullName;
    }

    private static void CheckAncestors(DirectoryInfo dir)
    {
        if (dir.Parent is not null) CheckAncestors(dir.Parent);
        if (!dir.Exists) return;
        RejectLink(dir.FullName);
        if (File.Exists(Path.Combine(dir.FullName, AddonRoot.SaveFileName)))
            throw new IOException("A mod library cannot be a sandbox profile.");
    }

    internal static string CheckImportPath(string root, string path)
    {
        var full = Path.GetFullPath(path);
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Only files inside this sandbox can be imported.");
        var current = root;
        foreach (var part in Path.GetRelativePath(root, full).Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, part);
            RejectLink(current);
        }
        return full;
    }

    internal static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Sandbox links are not allowed.");
    }
}
