using FireAxe.AwAUIApp.Platform;
using FireAxe.Resources;

namespace FireAxe.AwAUIApp.Services;

internal sealed class LibrarySession : IDisposable
{
    public AddonRoot? Root { get; private set; }
    // Library-bound views are constructed only after opening a root.
    public AddonRoot Library => Root ?? throw new InvalidOperationException(Texts.OpenDirectory);
    public IAppProfilePaths Profile { get; }
    public string? DirectoryPath => Root?.DirectoryPath;
    public string Title => DirectoryPath == null ? "FireAxe Next" : $"FireAxe Next - {DirectoryPath}";
    public string GamePath => Root?.GamePath ?? Settings.GamePath;
    public bool IsSandbox => Profile.IsSandbox;
    internal AddonImportQueue? CurrentImports { get; private set; }
    internal AddonImportQueue Imports => CurrentImports ?? throw new InvalidOperationException(Texts.OpenDirectory);
    internal string? PendingDirectory { get; private set; }
    internal Exception? StartupError { get; private set; }
    internal int? SyntheticCount { get; private set; }

    private sealed class OfflineHttp : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable) { RequestMessage = request });
    }

    private sealed class OfflineDownloads : IDownloadService
    {
        public IDownloadItem Download(string url, string filePath) =>
            throw new IOException("External downloads are disabled in this sandbox.");
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private readonly HttpClient _http;
    private readonly IProxyLease? _route;
    private readonly IDownloadService _downloads;
    private readonly List<IDownloadItem> _items = [];
    private bool _disposed;
    internal AppSettings Settings { get; }
    internal bool Online { get; }
    internal HttpClient OfflineHttpClient => _http;
    internal IDownloadItem[] ActiveDownloads()
    {
        lock (_items)
        {
            _items.RemoveAll(d => d.Status.IsCompleted());
            return [.. _items];
        }
    }

    private void Track(IDownloadItem item)
    {
        lock (_items)
        {
            _items.RemoveAll(d => d.Status.IsCompleted());
            _items.Add(item);
        }
    }

    internal string DefaultGamePath => Path.Join(DirectoryPath, "game");

    internal string ValidateGamePath(string path)
    {
        if (!IsSandbox)
        {
            if (path.Length == 0) return "";
            if (!GamePathUtils.CheckValidity(path) || path.StartsWith(@"\\", StringComparison.Ordinal))
                throw new ArgumentException(Texts.InvalidFilePath);
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        var canonical = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        // The only valid roots are the fixture game and isolated games under this profile.
        if (!canonical.Equals(DefaultGamePath, StringComparison.OrdinalIgnoreCase) &&
            !canonical.StartsWith(Path.Join(Profile.RootDirectory, "games") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(Texts.InvalidFilePath);
        SandboxProfilePaths.CheckImportPath(Profile.RootDirectory, GamePathUtils.GetAddonsPath(canonical));
        if (!Directory.Exists(GamePathUtils.GetAddonsPath(canonical))) throw new ArgumentException(Texts.InvalidFilePath);
        return canonical;
    }

    internal void ApplySettings()
    {
        if (Root == null) return;
        ConfigureRoot(Root);
        if (Settings.GamePath != Root.GamePath && (!IsSandbox || Settings.GamePath.Length != 0))
            Root.GamePath = ValidateGamePath(Settings.GamePath);
    }

    private void ConfigureRoot(AddonRoot root)
    {
        root.ParentSettings = Settings;
        root.UpdateWorkshopSourceGeneration(Settings.WorkshopMetadataSourcePriority,
            Settings.IsSteamAnonymousWorkshopMetadataEnabled, Settings.IsThirdPartyWorkshopMetadataEnabled);
    }

    private LibrarySession(IAppProfilePaths profile, bool online, HttpMessageHandler? handler, IDownloadService? downloads)
    {
        Profile = profile;
        Settings = new(profile);
        Online = online;
        _route = online && handler == null ? Settings.Routes.Acquire() : null;
        _http = _route?.Http ?? new HttpClient(handler ?? new OfflineHttp());
        _downloads = downloads ?? (online ? new DownloadService(new(), Settings.Routes) : new OfflineDownloads());
        Settings.PropertyChanged += ConflictSettingsChanged;
    }

    internal AddonRoot LoadRoot(string directory, bool higherVersion = false)
    {
        var root = new AddonRoot
        {
            TaskScheduler = !IsSandbox && SynchronizationContext.Current != null
                ? TaskScheduler.FromCurrentSynchronizationContext() : TaskScheduler.Default,
            HttpClient = _http,
            DownloadService = _downloads,
            ProxyGenerations = Online ? Settings.Routes : null,
            SteamAnonymousMetadataClient = Online ? Settings.SteamAnonymousMetadataClient : null,
            UseSteamAnonymousWorkshopApi = false,
            UseThirdPartyWorkshopApi = false,
            DirectoryPath = directory,
            GamePath = IsSandbox ? Path.Combine(directory, "game") : Settings.GamePath
        };
        try
        {
            ConfigureRoot(root);
            using (root.BlockAutoCheck()) root.LoadFile(higherVersion);
            return root;
        }
        catch
        {
            root.DisposeAsync().AsTask().GetAwaiter().GetResult();
            throw;
        }
    }

    internal void SetRoot(AddonRoot? next)
    {
        if (Root != null) Root.NewDownloadItem -= Track;
        foreach (var item in ActiveDownloads()) item.Cancel();
        Root = next;
        CurrentImports = next == null ? null : new AddonImportQueue(next);
        if (next != null) next.NewDownloadItem += Track;
    }

    internal static Version? CheckDirectory(string path)
    {
        if (!Directory.Exists(path)) throw new DirectoryNotFoundException(path);
        if (GamePathUtils.IsAddonsPath(path)) throw new ArgumentException(Texts.DontOpenGameAddonsDirectory);
        try
        {
            var text = File.ReadAllText(Path.Join(path, AddonRoot.VersionFileName));
            return Version.TryParse(text, out var version) && version > AppGlobal.Version ? version : null;
        }
        catch (FileNotFoundException) { return null; }
    }

    public static LibrarySession OpenProduction(IAppProfilePaths profile, string? initialDirectory = null,
        bool deferUntilMounted = false)
    {
        if (profile.IsSandbox) throw new ArgumentException(nameof(profile));
        var session = new LibrarySession(profile, true, null, null);
        var path = initialDirectory ?? session.Settings.LastOpenDirectory;
        if (path == null) return session;
        // Persist the cleared value before touching the library to avoid a startup crash loop.
        session.Settings.LastOpenDirectory = null;
        session.Settings.TrySave();
        if (!Directory.Exists(path)) return session;
        try
        {
            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (deferUntilMounted || CheckDirectory(path) != null) session.PendingDirectory = path;
            else
            {
                session.SetRoot(session.LoadRoot(path));
                session.Library.Check();
                session.Settings.LastOpenDirectory = path;
                session.Settings.TrySave();
            }
        }
        catch (Exception ex)
        {
            session.StartupError = ex;
            Serilog.Log.Error(ex, "Failed to restore library");
        }
        return session;
    }

    private async void ConflictSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_disposed || Root is not { IsValid: true } root || e.PropertyName != nameof(AppSettings.VpkAddonConflictCheckSettings)) return;
        try { await root.CheckVpkAddonConflictsAsync(); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Serilog.Log.Warning(ex, "Failed to recheck VPK conflicts"); }
    }

    public static LibrarySession OpenSandbox(IAppProfilePaths profile, int count, HttpMessageHandler? handler = null,
        IDownloadService? downloads = null, bool online = false)
    {
        if (!profile.IsSandbox) throw new ArgumentException(nameof(profile));
        var directory = Path.Combine(profile.LibrariesDirectory, $"sample-{count}");
        // A previous push creates file symlinks inside the fixture's addons directory.
        // Never traverse a directory link, a chained link or a target outside this library.
        bool IsDeployedFile(FileInfo file)
        {
            if (!string.Equals(file.DirectoryName, GamePathUtils.GetAddonsPath(Path.Join(directory, "game")), StringComparison.OrdinalIgnoreCase)
                || !System.Text.RegularExpressions.Regex.IsMatch(file.Name, @"\Afireaxe_link_[0-9a-f]+\.vpk\z")
                || file.LinkTarget is not { } target || !Path.IsPathFullyQualified(target)
                || !target.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase)) return false;
            var full = Path.GetFullPath(target);
            if (full.StartsWith(Path.Join(directory, "game") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
            return File.Exists(SandboxProfilePaths.CheckImportPath(directory, full));
        }
        Synthetic.PrepareIn(profile.LibrariesDirectory, directory, count, IsDeployedFile);
        var session = new LibrarySession(profile, online, handler, downloads) { SyntheticCount = count };
        try
        {
            session.SetRoot(session.LoadRoot(directory));
            if (!string.IsNullOrEmpty(session.Settings.GamePath))
            {
                try { session.Library.GamePath = session.ValidateGamePath(session.Settings.GamePath); }
                catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException)
                {
                    session.Settings.GamePath = session.DefaultGamePath;
                }
            }
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    public LibrarySession OpenSibling(string path)
    {
        var dir = new DirectoryInfo(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)));
        if (!string.Equals(dir.Parent?.FullName, Profile.LibrariesDirectory, StringComparison.OrdinalIgnoreCase)
            || !dir.Name.StartsWith("sample-", StringComparison.Ordinal)
            || !int.TryParse(dir.Name.AsSpan(7), out var count) || dir.Name != $"sample-{count}"
            || !dir.Exists)
            throw new IOException("Select a synthetic library inside " + Profile.LibrariesDirectory);
        return OpenSandbox(Profile, count, online: Online);
    }

    internal string CheckLibraryFile(string path)
    {
        var directory = Library.DirectoryPath;
        if (IsSandbox) return SandboxProfilePaths.CheckImportPath(directory, path);
        // A redirected library is valid, but maintenance must never follow a link out of it.
        var full = Path.GetFullPath(path);
        var relative = Path.GetRelativePath(directory, full);
        if (relative is "." or ".." || Path.IsPathRooted(relative)
            || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new IOException(Texts.InvalidFilePath);
        var current = directory;
        foreach (var part in relative.Split(Path.DirectorySeparatorChar))
        {
            current = Path.Join(current, part);
            if (!Path.Exists(current) && current == full && new FileInfo(current).LinkTarget == null) break;
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException(Texts.InvalidFilePath);
        }
        return full;
    }

    internal string CheckImportPath(string path) => IsSandbox
        ? SandboxProfilePaths.CheckImportPath(Profile.RootDirectory, path) : Path.GetFullPath(path);

    public Task<DropImportResult?> ImportAsync(AddonGroup? group, string[] paths, CancellationToken ct,
        Action<int, int, string, int, int>? progress = null, Func<ZipNamePrompt, Task<ZipNameSelection?>>? choose = null)
    {
        var files = paths.Select(CheckImportPath).ToArray();
        return Imports.DropAsync(group, files, progress, choose, ct);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Settings.PropertyChanged -= ConflictSettingsChanged;
        var old = Root;
        SetRoot(null);
        old?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _downloads.DisposeAsync().AsTask().GetAwaiter().GetResult();
        if (_route != null) _route.Dispose();
        else _http.Dispose();
        Settings.Dispose();
    }
}
