using System.Globalization;
using FireAxe.ViewModels;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Imaging;
using AwAUI.UI;
using FireAxe;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Theme;
using FireAxe.Resources;

namespace FireAxe.AwAUIApp.Services;

internal static class AppLocalization
{
    public static bool IsEnglish { get; private set; }

    public static void SetEnglish(bool english)
    {
        IsEnglish = english;
        var culture = CultureInfo.GetCultureInfo(english ? "en" : "zh-Hans");
        CultureInfo.CurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        Texts.Culture = culture;
    }
}

internal sealed class ThumbnailCacheService : IDisposable
{
    private const int MetadataLifetimeMs = 2000;
    private readonly SemaphoreSlim _gate = new(2);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _sync = new();
    private readonly Dictionary<string, (FileStamp Stamp, long Until)> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (bool Exists, long Until)> _directories = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<AddonNode, (PathKey Key, string? Image, string? Original, long Until)> _paths = [];
    private readonly Dictionary<KeyInfo, (Entry Image, LinkedListNode<KeyInfo> Node)> _cache = [];
    private readonly LinkedList<KeyInfo> _order = [];
    private readonly Dictionary<KeyInfo, PendingLoad> _pending = [];
    private readonly Dictionary<KeyInfo, long> _failed = [];
    private readonly Dictionary<string, Archive> _archives = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RemoteFlight> _remote = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string? Url, FileStamp Stamp, long Until)> _checkedSources = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<Task> _workers = [];
    internal event Action<string?>? Changed;
    private int _revision;
    internal int Revision => Volatile.Read(ref _revision);
    private long _size;
    private int _generation;
    private bool _disposed;

    internal readonly record struct FileStamp(long Length, long Modified, int Generation);
    private readonly record struct KeyInfo(string Path, int Edge, FileStamp Stamp, bool Embedded);
    private readonly record struct PathKey(string? Parent, string Name, string? Custom, AddonNode? Actual,
        string? SourceParent, string? SourceName, string? SourceCustom, string? VpkPath,
        ulong? PublishedId, ulong? FormerId, string? Url);
    internal readonly record struct Cover(string? Image, AddonNode? Actual, string? Original = null,
        string? Url = null, bool Online = false, string? Archive = null);

    private sealed class Archive(FileStamp stamp)
    {
        internal readonly FileStamp Stamp = stamp;
        internal bool Empty;
        internal ArchiveRead? Read;
    }

    private class Flight(CancellationToken lifetime)
    {
        internal int Subscribers;
        internal bool Completed;
        internal readonly CancellationTokenSource Stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        internal Task Cancellation = Task.CompletedTask;

        // CancelAsync signals immediately without running foreign callbacks under _sync.
        internal void Cancel()
        {
            if (!Stop.IsCancellationRequested) Cancellation = Stop.CancelAsync();
        }
    }

    private sealed class PendingLoad(CancellationToken lifetime) : Flight(lifetime)
    {
        internal Task Task = null!;
    }

    private sealed class ArchiveRead(CancellationToken lifetime) : Flight(lifetime)
    {
        internal Task<byte[]?> Task = null!;
    }

    // A changed URL supersedes the old writer for this destination. A null
    // URL is resolved once by the flight, shared even across different sizes.
    private sealed class RemoteFlight(string? url, CancellationToken lifetime) : Flight(lifetime)
    {
        internal string? Url = url;
        internal readonly List<CancellationTokenRegistration> Registrations = [];
    }

    // FromBitmap is non-owning in AwAUI 0.4.2. One reference belongs to the cache,
    // one to each mounted cover. Neither eviction nor Clear may free a live image.
    internal sealed class Entry(Bitmap bitmap)
    {
        private int _owners = 1;
        private byte[]? _png;
        internal Bitmap Bitmap { get; } = bitmap;
        internal ImageSource Source { get; } = ImageSource.FromBitmap(bitmap);
        internal long Bytes => (long)Bitmap.RowBytes * Bitmap.Height;
        internal void Retain() => Interlocked.Increment(ref _owners);
        internal void Release()
        {
            if (Interlocked.Decrement(ref _owners) == 0) Bitmap.Dispose();
        }

        // Only the dependency tree's remote-download callback needs PNG bytes.
        internal byte[] Png()
        {
            lock (this) return _png ??= PngCodec.Encode(Bitmap);
        }
    }

    private readonly int _archiveDwellMs, _remoteDwellMs;
    internal ThumbnailCacheService(long limit = 32L * 1024 * 1024, int archiveDwellMs = 40, int remoteDwellMs = 75)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(archiveDwellMs);
        ArgumentOutOfRangeException.ThrowIfNegative(remoteDwellMs);
        _limit = limit;
        _archiveDwellMs = archiveDwellMs;
        _remoteDwellMs = remoteDwellMs;
    }
    private readonly long _limit;

    public string[] SampleCovers { get; private set; } = [];

    public void EnsureSandboxCovers(string sandboxDir)
    {
        if (SampleCovers.Length > 0) return;
        string coverDir = Directory.CreateDirectory(Path.Combine(sandboxDir, "covers")).FullName;
        SandboxProfilePaths.RejectLink(coverDir);
        (byte R1, byte G1, byte B1, byte R2, byte G2, byte B2)[] palettes =
        [
            (46, 98, 198, 28, 54, 120),
            (32, 152, 118, 18, 86, 68),
            (196, 112, 42, 128, 62, 22),
            (126, 74, 198, 72, 40, 122),
            (188, 64, 88, 116, 36, 52),
            (54, 146, 182, 28, 86, 112),
            (136, 142, 54, 82, 86, 28),
            (92, 108, 134, 48, 58, 76),
        ];

        var paths = new string[palettes.Length];
        for (int i = 0; i < palettes.Length; i++)
        {
            string file = Path.Combine(coverDir, $"sample_{i}.png");
            paths[i] = file;
            if (File.Exists(file)) SandboxProfilePaths.RejectLink(file);
            else
            {
                var p = palettes[i];
                const int size = 160;
                using var bmp = new Bitmap(new PixelSize(size, size), PixelFormat.Rgba8888);
                for (int y = 0; y < size; y++)
                {
                    var row = bmp.GetRow(y);
                    double t = (double)y / (size - 1);
                    byte r = (byte)(p.R1 + (p.R2 - p.R1) * t);
                    byte g = (byte)(p.G1 + (p.G2 - p.G1) * t);
                    byte b = (byte)(p.B1 + (p.B2 - p.B1) * t);
                    for (int x = 0; x < size; x++)
                    {
                        bool accent = x > 14 && x < size - 14 && y > size - 44 && y < size - 22 && ((x / 10 + y / 10) % 2 == 0);
                        bool band = y >= 18 && y <= 26 && x >= 18 && x <= 74;
                        int off = x * 4;
                        row[off] = accent ? (byte)245 : band ? (byte)255 : r;
                        row[off + 1] = accent ? (byte)248 : band ? (byte)255 : g;
                        row[off + 2] = accent ? (byte)255 : band ? (byte)255 : b;
                        row[off + 3] = accent ? (byte)42 : band ? (byte)170 : (byte)255;
                    }
                }
                PngCodec.Save(bmp, file);
            }
        }
        SampleCovers = paths;
    }

    public string? ResolveCoverPath(AddonNode node, bool isSandbox) => Resolve(node, isSandbox).Image;

    internal Cover Resolve(AddonNode node, bool isSandbox)
    {
        var actual = node is RefAddonNode reference ? reference.ActualSourceAddon : node;
        var workshop = actual as WorkshopVpkAddon;
        var parent = node.Parent.FileSystemPath;
        var key = new PathKey(parent, node.Name, node.CustomImagePath, actual, actual?.Parent.FileSystemPath,
            actual?.Name, actual?.CustomImagePath, (actual as VpkAddon)?.VpkFilePath, workshop?.PublishedFileId,
            (actual as LocalVpkAddon)?.FormerPublishedFileId, workshop?.PreviewSource);
        long now = Environment.TickCount64;
        lock (_sync)
        {
            if (!_paths.TryGetValue(node, out var hit) || hit.Until <= now || hit.Key != key)
            {
                // Skip Core's six linked-image probes only for missing directories.
                // References and custom paths still use Core's validation and precedence.
                var image = node is RefAddonNode || DirectoryExists(parent, now)
                    ? node.ActualImageFilePath : node.CustomImageFullPath;
                var original = workshop?.GetImageCacheFilePath() ?? (key.FormerId is ulong id
                    ? Path.Join(node.Root.CacheDirectoryPath, $"workshop_image_{id}") : null);
                if (_paths.Count >= 8192) _paths.Clear();
                _paths[node] = hit = (key, image, original, now + MetadataLifetimeMs);
            }
            if (hit.Image != null && Stamp(hit.Image).Length >= 0) return new(hit.Image, actual);
            if (actual is AddonGroup) return new(null, actual);

            bool online = !isSandbox && workshop?.PublishedFileId != null && node.Root.ProxyGenerations != null;
            if (hit.Original != null && DirectoryExists(node.Root.CacheDirectoryPath, now) && Stamp(hit.Original).Length >= 0)
                return new(hit.Original, actual, hit.Original, key.Url, online, key.VpkPath);

            string? archive = key.VpkPath;
            if (archive != null && (!DirectoryExists(Path.GetDirectoryName(archive), now) || Stamp(archive).Length < 0))
                archive = null;
            if (archive == null && isSandbox && SampleCovers.Length > 0)
            {
                int hash = node.Id.GetHashCode() & int.MaxValue;
                return new(hash % 5 >= 3 ? null : SampleCovers[hash % SampleCovers.Length], actual);
            }
            return new(null, actual, hit.Original, key.Url, online, archive);
        }
    }

    private bool DirectoryExists(string? path, long now)
    {
        if (path == null) return false;
        if (_directories.TryGetValue(path, out var hit) && hit.Until > now) return hit.Exists;
        if (_directories.Count >= 1024) _directories.Clear();
        bool exists = Directory.Exists(path);
        _directories[path] = (exists, now + MetadataLifetimeMs);
        return exists;
    }

    public static string Key(string path, int edge)
    {
        var f = new FileInfo(path);
        return f.Exists ? $"{path}|{f.Length}|{f.LastWriteTimeUtc.Ticks}|{edge}" : path;
    }

    internal FileStamp Stamp(string path)
    {
        lock (_sync)
        {
            long now = Environment.TickCount64;
            if (_files.TryGetValue(path, out var hit) && hit.Until > now) return hit.Stamp;
            var file = new FileInfo(path);
            var stamp = file.Exists ? new FileStamp(file.Length, file.LastWriteTimeUtc.Ticks, _generation)
                : new FileStamp(-1, 0, _generation);
            if (_files.Count >= 8192) _files.Clear();
            _files[path] = (stamp, now + MetadataLifetimeMs);
            return stamp;
        }
    }

    internal void RefreshPaths()
    {
        lock (_sync)
        {
            _paths.Clear();
            _directories.Clear();
            _files.Clear();
            _failed.Clear();
            _checkedSources.Clear();
        }
    }

    internal void Invalidate(AddonNode node, Cover cover)
    {
        lock (_sync)
        {
            _paths.Remove(node);
            if (cover.Actual != null) _paths.Remove(cover.Actual);
            _directories.Clear();
            if (cover.Image != null) _files.Remove(cover.Image);
            if (cover.Original != null)
            {
                _files.Remove(cover.Original);
                _checkedSources.Remove(cover.Original);
            }
            if (cover.Archive != null)
            {
                _files.Remove(cover.Archive);
                _archives.Remove(cover.Archive);
            }
            _failed.Clear();
        }
    }

    private bool Unavailable(KeyInfo key) => key.Stamp.Length < 0 ||
        _failed.GetValueOrDefault(key) > Environment.TickCount64 ||
        key.Embedded && _archives.TryGetValue(key.Path, out var archive) && archive.Stamp == key.Stamp && archive.Empty;

    internal bool TryAcquire(string path, int edge, out Entry? entry, bool embedded = false)
    {
        lock (_sync)
        {
            entry = null;
            if (_disposed) return true;
            var key = new KeyInfo(path, edge, Stamp(path), embedded);
            if (Unavailable(key)) return true;
            if (!_cache.TryGetValue(key, out var hit)) return false;
            _order.Remove(hit.Node);
            _order.AddLast(hit.Node);
            entry = hit.Image;
            entry.Retain();
            return true;
        }
    }

    internal async Task LoadAsync(string path, int edge, CancellationToken ct, VpkAddon? archive = null)
    {
        ct.ThrowIfCancellationRequested();
        PendingLoad pending;
        KeyInfo key;
        lock (_sync)
        {
            if (_disposed) return;
            key = new(path, edge, Stamp(path), archive != null);
            if (Unavailable(key) || _cache.ContainsKey(key)) return;
            if (!_pending.TryGetValue(key, out pending!))
            {
                _pending[key] = pending = new(_lifetime.Token);
                Track(pending.Task = Task.Run(() => FillAsync(key, archive, pending)));
            }
            pending.Subscribers++;
        }
        try { await pending.Task.WaitAsync(ct).ConfigureAwait(false); }
        finally
        {
            lock (_sync)
            {
                if (--pending.Subscribers == 0 && !pending.Completed)
                {
                    _pending.Remove(key);
                    pending.Cancel();
                }
            }
        }
    }

    private async Task FillAsync(KeyInfo key, VpkAddon? archive, PendingLoad pending)
    {
        var token = pending.Stop.Token;
        try
        {
            if (archive != null) await Task.Delay(_archiveDwellMs, token).ConfigureAwait(false);
            await _gate.WaitAsync(token).ConfigureAwait(false);
            WindowsThumbnail? frame = null;
            try
            {
                lock (_sync) if (_disposed || token.IsCancellationRequested || _generation != key.Stamp.Generation) return;
                if (archive == null) frame = Decode(key.Path, key.Edge);
                else
                {
                    if (!archive.IsValid || archive.VpkFilePath != key.Path) return;
                    var bytes = await ReadArchiveAsync(archive, key, token).ConfigureAwait(false);
                    if (bytes == null || token.IsCancellationRequested) return;
                    frame = Decode(bytes, key.Edge);
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                or InvalidOperationException or ArgumentException) { }
            finally { _gate.Release(); }
            if (frame != null) Store(key, frame, token);
            else lock (_sync)
            {
                if (_disposed || token.IsCancellationRequested || _generation != key.Stamp.Generation) return;
                if (_failed.Count >= 1024) _failed.Clear();
                _failed[key] = Environment.TickCount64 + MetadataLifetimeMs;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            lock (_sync)
            {
                pending.Completed = true;
                if (_pending.GetValueOrDefault(key) == pending) _pending.Remove(key);
            }
            await pending.Cancellation.ConfigureAwait(false);
            lock (_sync) pending.Stop.Dispose();
        }
    }

    // The tile and inspector may need different bitmaps from the same VPK.
    // Share the extraction, then let Core keep only its weak reference to the bytes.
    private async Task<byte[]?> ReadArchiveAsync(VpkAddon addon, KeyInfo key, CancellationToken token)
    {
        Archive archive;
        ArchiveRead read;
        lock (_sync)
        {
            if (_disposed || token.IsCancellationRequested || key.Stamp != Stamp(key.Path)) return null;
            if (!_archives.TryGetValue(key.Path, out archive!) || archive.Stamp != key.Stamp)
            {
                if (archive != null) addon.ClearImageCache();
                if (_archives.Count >= 8192) _archives.Clear();
                _archives[key.Path] = archive = new(key.Stamp);
            }
            if (archive.Empty) return null;
            if (archive.Read == null)
            {
                archive.Read = read = new(_lifetime.Token);
                read.Task = Task.Run(() => ExtractAsync(addon, archive, read));
                // FillAsync handles extraction errors. Shutdown only needs the file
                // handle drained, even if all consumers have already gone away.
                Track(read.Task.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default));
            }
            else read = archive.Read;
            read.Subscribers++;
        }
        try { return await read.Task.WaitAsync(token).ConfigureAwait(false); }
        finally
        {
            lock (_sync)
            {
                if (--read.Subscribers == 0 && !read.Completed)
                {
                    archive.Read = null;
                    read.Cancel();
                }
            }
        }
    }

    private async Task<byte[]?> ExtractAsync(VpkAddon addon, Archive archive, ArchiveRead read)
    {
        var token = read.Stop.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            // Drain Core on the default scheduler. A UI scheduler may be closing.
            var wait = addon.Root.TaskScheduler == TaskScheduler.Default ? CancellationToken.None : token;
            var bytes = await addon.GetImageAllowCacheAsync(wait).ConfigureAwait(false);
            lock (_sync) if (bytes == null && !token.IsCancellationRequested) archive.Empty = true;
            return bytes;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return null; }
        finally
        {
            lock (_sync)
            {
                read.Completed = true;
                if (archive.Read == read) archive.Read = null;
            }
            await read.Cancellation.ConfigureAwait(false);
            read.Stop.Dispose();
        }
    }

    private static WindowsThumbnail? Decode(byte[] bytes, int edge)
    {
        if (edge <= 0 || bytes.Length is <= 0 or > 32 * 1024 * 1024) return null;
        try { return WindowsThumbnail.Decode(bytes, edge); }
        catch (Exception error) when (error is InvalidDataException or PlatformNotSupportedException)
        {
            using var input = new MemoryStream(bytes, writable: false);
            return DecodeWithoutWic(input, edge);
        }
    }

    private static WindowsThumbnail? Decode(string path, int edge)
    {
        if (edge <= 0 || new FileInfo(path).Length is <= 0 or > 32 * 1024 * 1024) return null;
        try { return WindowsThumbnail.Decode(path, edge); }
        catch (Exception error) when (error is InvalidDataException or PlatformNotSupportedException)
        {
            return DecodeWithoutWic(path, edge);
        }
    }

    private void Store(KeyInfo key, WindowsThumbnail frame, CancellationToken token)
    {
        if (token.IsCancellationRequested) return;
        var bitmap = new Bitmap(new PixelSize(frame.Width, frame.Height), PixelFormat.Bgra8888);
        var entry = new Entry(bitmap);
        try
        {
            for (int row = 0; row < frame.Height; row++)
                frame.Pixels.AsSpan(row * frame.Width * 4, frame.Width * 4).CopyTo(bitmap.GetRow(row));
            lock (_sync)
            {
                if (_disposed || token.IsCancellationRequested || key.Stamp != Stamp(key.Path) || entry.Bytes > _limit || _cache.ContainsKey(key)) return;
                _failed.Remove(key);
                while (_size + entry.Bytes > _limit || _order.Count >= 512)
                {
                    var old = _order.First!.Value;
                    _order.RemoveFirst();
                    _cache.Remove(old, out var evicted);
                    _files.Remove(old.Path);
                    _size -= evicted.Image.Bytes;
                    evicted.Image.Release();
                }
                _cache.Add(key, (entry, _order.AddLast(key)));
                _size += entry.Bytes;
                entry.Retain();
            }
        }
        finally { entry.Release(); }
    }

    // Only mounted consumers request work. Metadata/sidecar IO and downloads
    // never run on the UI thread, including when a decoded entry is already hot.
    internal void CheckWorkshop(Cover cover, int edge, bool decoded, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested || cover.Actual is not WorkshopVpkAddon workshop || cover.Original is not { } path ||
            !cover.Online && (!decoded || cover.Url == null)) return;
        lock (_sync)
        {
            if (_disposed) return;
            if (_remote.TryGetValue(path, out var current))
            {
                if (current.Url == cover.Url || current.Url == null || cover.Url == null)
                {
                    Subscribe(path, current, ct);
                    return;
                }
                current.Cancel();
            }
            else if (_checkedSources.TryGetValue(path, out var check) && check.Url == cover.Url &&
                check.Stamp == Stamp(path) && check.Until > Environment.TickCount64) return;
            var flight = _remote[path] = new(cover.Url, _lifetime.Token);
            Subscribe(path, flight, ct);
            Track(Task.Run(() => RefreshOriginalAsync(workshop, path, flight, cover.Online, edge, decoded)));
        }
    }

    private void Subscribe(string path, RemoteFlight flight, CancellationToken ct)
    {
        flight.Subscribers++;
        if (!ct.CanBeCanceled) return;
        flight.Registrations.Add(ct.Register(() =>
        {
            lock (_sync)
            {
                if (flight.Completed || --flight.Subscribers != 0) return;
                if (_remote.GetValueOrDefault(path) == flight) _remote.Remove(path);
                flight.Cancel();
            }
        }));
    }

    private async Task RefreshOriginalAsync(WorkshopVpkAddon workshop, string path, RemoteFlight flight,
        bool online, int edge, bool decoded)
    {
        var token = flight.Stop.Token;
        bool saved = false, verified = false;
        try
        {
            await Task.Delay(_remoteDwellMs, token).ConfigureAwait(false);
            if (decoded && PreviewFiles.Matches(path, flight.Url))
            {
                if (flight.Url != null && !File.Exists(path + ".source") && !token.IsCancellationRequested)
                    PreviewFiles.RememberSource(path, flight.Url);
                verified = true;
                return;
            }
            if (!online || workshop.Root.ProxyGenerations is not { } routes) return;
            saved = await PreviewFiles.WithOriginalFallbackAsync(path, async () =>
            {
                var root = workshop.Root;
                string? url = flight.Url;
                if (url == null)
                {
                    // Start Core's shared details request on its model scheduler.
                    // Shutdown can stop waiting even if a UI apply is still queued.
                    var details = await Task.Factory.StartNew(() => workshop.GetPublishedFileDetailsAllowCacheAsync(token),
                        token, TaskCreationOptions.None, root.TaskScheduler).Unwrap().WaitAsync(token).ConfigureAwait(false);
                    url = workshop.PreviewSource ?? details?.PreviewUrl;
                    lock (_sync) flight.Url = url;
                }
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) throw new HttpRequestException();
                return await PreviewDownload.UseAsync(routes, uri, root.CacheDirectoryPath, async (temp, ct) =>
                {
                    WindowsThumbnail frame;
                    await _gate.WaitAsync(ct).ConfigureAwait(false);
                    try { frame = Decode(temp, edge) ?? throw new InvalidDataException("Invalid workshop preview"); }
                    finally { _gate.Release(); }
                    ct.ThrowIfCancellationRequested();
                    if (!workshop.IsValid || workshop.GetImageCacheFilePath() != path || workshop.PreviewSource != url)
                        return false;
                    await PreviewFiles.SaveOriginalAsync(temp, path, url, edge, ct).ConfigureAwait(false);
                    FileStamp stamp;
                    lock (_sync)
                    {
                        ct.ThrowIfCancellationRequested();
                        _paths.Remove(workshop);
                        _directories.Remove(root.CacheDirectoryPath);
                        _files.Remove(path);
                        stamp = Stamp(path);
                    }
                    Store(new(path, edge, stamp, false), frame, ct);
                    return true;
                }, token).ConfigureAwait(false);
            }, async original =>
            {
                // A stale but readable original remains visible on any fetch,
                // validation or save failure. Other sizes share the same flight.
                await LoadAsync(original, edge, token).ConfigureAwait(false);
                return false;
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { /* Optional preview. Retry on the next refresh or after backoff. */ }
        finally
        {
            lock (_sync)
            {
                if (_remote.GetValueOrDefault(path) == flight)
                {
                    _remote.Remove(path);
                    if (!token.IsCancellationRequested)
                    {
                        if (_checkedSources.Count >= 8192) _checkedSources.Clear();
                        _checkedSources[path] = (flight.Url, Stamp(path),
                            Environment.TickCount64 + (verified || saved ? 300_000 : 10_000));
                    }
                }
                flight.Completed = true;
            }
            // Completed flights cannot gain subscribers. Callbacks may be waiting for _sync.
            foreach (var registration in flight.Registrations) registration.Dispose();
            await flight.Cancellation.ConfigureAwait(false);
            flight.Stop.Dispose();
        }
        if (saved && !token.IsCancellationRequested)
        {
            Interlocked.Increment(ref _revision);
            Changed?.Invoke(path);
        }
    }

    private void Track(Task worker)
    {
        _workers.Add(worker);
        _ = worker.ContinueWith(done => { lock (_sync) _workers.Remove(done); },
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    internal Task<AnimatedImageDecoder?> OpenAnimationAsync(string path, CancellationToken token)
    {
        lock (_sync)
        {
            if (_disposed) return Task.FromResult<AnimatedImageDecoder?>(null);
            var task = Task.Run(() => AnimatedImageDecoder.TryOpen(path), token);
            Track(task);
            return task;
        }
    }

    public async Task<byte[]?> LoadScaledPngAsync(string? path, int edge, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(path)) return null;
        await LoadAsync(path, edge, ct).ConfigureAwait(false);
        if (!TryAcquire(path, edge, out var entry) || entry == null) return null;
        try { return entry.Png(); }
        finally { entry.Release(); }
    }

    internal static WindowsThumbnail? DecodeWithoutWic(string path, int edge)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return DecodeWithoutWic(input, edge);
    }

    // Decode by content, including extensionless originals and VPK bytes.
    // Require a complete first frame before an incoming file can replace a good one.
    private static WindowsThumbnail? DecodeWithoutWic(Stream input, int edge)
    {
        if (edge <= 0 || input.Length is <= 0 or > 32 * 1024 * 1024) return null;
        using var stream = new SkiaSharp.SKManagedStream(input, false);
        using var codec = SkiaSharp.SKCodec.Create(stream);
        if (codec == null) return null;
        var info = codec.Info;
        if (info.Width is <= 0 or > 65535 || info.Height is <= 0 or > 65535 ||
            (long)info.Width * info.Height > 8_500_000) return null;
        using var source = new SkiaSharp.SKBitmap(info.Width, info.Height, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul);
        if (codec.GetPixels(source.Info, source.GetPixels()) != SkiaSharp.SKCodecResult.Success) return null;
        double scale = Math.Min(1, (double)edge / Math.Max(source.Width, source.Height));
        using var scaled = scale == 1 ? null : source.Resize(
            new SkiaSharp.SKSizeI(Math.Max(1, (int)Math.Round(source.Width * scale)), Math.Max(1, (int)Math.Round(source.Height * scale))),
            new SkiaSharp.SKSamplingOptions(SkiaSharp.SKFilterMode.Linear));
        if (scale != 1 && scaled == null) return null;
        var image = scaled ?? source;
        return new(image.Width, image.Height, image.Bytes);
    }

    public void Clear()
    {
        lock (_sync)
        {
            ++_generation;
            Interlocked.Increment(ref _revision);
            RefreshPaths();
            foreach (var flight in _remote.Values) flight.Cancel();
            _remote.Clear();
            _archives.Clear();
            foreach (var entry in _cache.Values) entry.Image.Release();
            _cache.Clear();
            _order.Clear();
            _size = 0;
        }
        if (!_disposed) Changed?.Invoke(null);
    }

    internal Task PendingWork()
    {
        // Track includes every pending load, even after its final subscriber leaves.
        lock (_sync) return Task.WhenAll(_workers);
    }

    public void Dispose()
    {
        Task pending;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            Clear();
            pending = PendingWork();
        }
        _lifetime.Cancel();
        // WIC holds a file handle until Decode returns. A profile may be removed
        // right after disposal. Only worker tasks are joined, never a UI continuation.
        try { pending.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { }
        finally
        {
            _gate.Dispose();
            _lifetime.Dispose();
        }
    }
}

internal sealed partial class AddonCover(ThumbnailCacheService cache, string? path, int edge, bool isGroup,
    bool animated = false) : Component
{
    private CancellationTokenSource? _cts;
    private ImageSource? _source;
    private ThumbnailCacheService.Entry? _entry;
    private bool _checked, _hit;
    private AnimatedImageDecoder? _decoder;
    private Bitmap? _frame;
    private IDisposable? _timer;
    private bool _active;
    private bool _minimized;
    private bool _decoding;
    internal int FramesPresented { get; private set; }

    private AddonNode? _node;
    private AddonNode? _observedSource;
    private bool _sandbox, _tile, _badge;
    private ThumbnailCacheService.Cover _cover = new(path, null);
    private int _reloadPending, _revision;
    private int DecodeSize => animated ? 500 : 160;

    internal static AddonCover For(ThumbnailCacheService cache, AddonNode node, bool sandbox, int edge,
        bool animated = false, bool tile = false, bool badge = false)
    {
        int revision = cache.Revision;
        var cover = cache.Resolve(node, sandbox);
        var file = cover.Image ?? cover.Archive;
        var stamp = file == null ? default : cache.Stamp(file);
        return new(cache, cover.Image, edge, cover.Actual is AddonGroup, animated)
        {
            Key = (node, cover, stamp, edge, animated, tile, badge),
            _node = node, _cover = cover, _sandbox = sandbox, _tile = tile, _badge = badge, _revision = revision
        };
    }

    // AwAUI builds the live component before OnMount. Acquiring in the constructor
    // would also retain bitmaps for discarded carriers during reconciliation.
    private void CheckCache()
    {
        if (_checked) return;
        _checked = true;
        var file = _cover.Image ?? _cover.Archive;
        _hit = file == null || cache.TryAcquire(file, DecodeSize, out _entry, _cover.Image == null);
        _source = _entry?.Source;
    }

    protected override void OnMount()
    {
        if (_node != null)
        {
            Observe(_node);
            ObserveSource();
            cache.Changed += CacheChanged;
        }
        if (animated)
        {
            var host = Root!.Host!;
            _active = host.Window.IsActive;
            _minimized = host.Window.WindowState == AwAUI.Platform.WindowState.Minimized;
            host.WindowActivated += Activated;
            host.WindowStateChanged += StateChanged;
        }
        // A different view may have installed the original between this
        // carrier's construction and our subscription to the cache.
        if (_node != null && _revision != cache.Revision) QueueReload();
        else Start();
    }

    private void Observe(AddonNode node)
    {
        node.ImageChanged += ImageChanged;
        node.PropertyChanged += PropertyChanged;
    }

    private void Unobserve(AddonNode node)
    {
        node.ImageChanged -= ImageChanged;
        node.PropertyChanged -= PropertyChanged;
    }

    private void ObserveSource()
    {
        var source = _node is RefAddonNode ? _cover.Actual : null;
        if (_observedSource == source) return;
        if (_observedSource != null) Unobserve(_observedSource);
        _observedSource = source;
        if (source != null) Observe(source);
    }

    private void PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        // On the first details response with no original on disk, Core sets
        // PreviewSource but only raises PublishedFileDetailsCache.
        if (args.PropertyName == nameof(WorkshopVpkAddon.PublishedFileDetailsCache) &&
            sender is WorkshopVpkAddon workshop && _cover.Original != null && _cover.Url != workshop.PreviewSource)
            ImageChanged();
        if (args.PropertyName is nameof(AddonNode.CustomImagePath) or nameof(LocalVpkAddon.FormerPublishedFileId)
            or nameof(AddonNode.Name)) ImageChanged();
    }

    private void ImageChanged()
    {
        cache.Invalidate(_node!, _cover);
        QueueReload();
    }

    private void CacheChanged(string? path)
    {
        if (path == null || path == _cover.Original) QueueReload();
    }

    private void QueueReload()
    {
        if (Interlocked.Exchange(ref _reloadPending, 1) != 0) return;
        Root?.Host?.Dispatcher?.Post(() =>
        {
            _reloadPending = 0;
            if (!IsMounted || _node is not { IsValid: true, IsPendingDeletion: false }) return;
            Stop();
            _cover = cache.Resolve(_node, _sandbox);
            ObserveSource();
            Start();
            Invalidate();
        });
    }

    private void Start()
    {
        CheckCache();
        if (_cover.Image == null) cache.CheckWorkshop(_cover, DecodeSize, false, (_cts ??= new()).Token);
        if (!_hit) Load((_cover.Image ?? _cover.Archive)!, _cover.Image == null);
        else if (_cover.Image != null) ImageReady();
    }

    private void ImageReady()
    {
        cache.CheckWorkshop(_cover, DecodeSize, _entry != null, (_cts ??= new()).Token);
        if (_entry == null && _cover.Archive is { } archive) Load(archive, true);
        else if (animated && _entry != null) OpenAnimation(_cover.Image!);
    }

    private async void Load(string file, bool embedded)
    {
        var dispatcher = Root!.Host!.Dispatcher!;
        var token = (_cts ??= new()).Token;
        try
        {
            await cache.LoadAsync(file, DecodeSize, token, embedded ? _cover.Actual as VpkAddon : null).ConfigureAwait(false);
            if (token.IsCancellationRequested) return;
            dispatcher.Post(() =>
            {
                if (token.IsCancellationRequested || !IsMounted) return;
                cache.TryAcquire(file, DecodeSize, out _entry, embedded);
                _source = _entry?.Source;
                if (_source != null) Invalidate();
                if (!embedded) ImageReady();
            });
        }
        catch (OperationCanceledException) { }
    }

    private async void OpenAnimation(string file)
    {
        var dispatcher = Root!.Host!.Dispatcher!;
        var token = (_cts ??= new()).Token;
        try
        {
            var decoder = await cache.OpenAnimationAsync(file, token).ConfigureAwait(false);
            if (decoder == null) return;
            if (token.IsCancellationRequested) { decoder.Dispose(); return; }
            dispatcher.Post(() =>
            {
                if (token.IsCancellationRequested || !IsMounted) { decoder.Dispose(); return; }
                _decoder = decoder;
                Resume();
            });
        }
        catch (OperationCanceledException) { }
    }

    private void Activated(bool active) { _active = active; Resume(); }
    private void StateChanged(AwAUI.Platform.WindowState state)
    {
        _minimized = state == AwAUI.Platform.WindowState.Minimized;
        Resume();
    }

    private void Resume()
    {
        _timer?.Dispose();
        _timer = null;
        if (IsMounted && _active && !_minimized && !_decoding && _decoder != null) Advance();
    }

    private async void Advance()
    {
        if (_decoder is not { } decoder || !_active || _minimized || _decoding) return;
        _decoding = true;
        var dispatcher = Root!.Host!.Dispatcher!;
        var token = _cts!.Token;
        int delay = await Task.Run(() => decoder.TryAdvance(out int ms) ? ms : 0).ConfigureAwait(false);
        if (token.IsCancellationRequested) { decoder.Dispose(); return; }
        dispatcher.Post(() => Present(decoder, delay));
    }

    private void Present(AnimatedImageDecoder decoder, int delay)
    {
        if (_decoder != decoder) { decoder.Dispose(); return; }
        _decoding = false;
        if (!IsMounted || delay == 0)
        {
            decoder.Dispose();
            _decoder = null;
            return;
        }
        if (!_active || _minimized) return;
        var pixels = decoder.Frame;
        var bmp = new Bitmap(new PixelSize(pixels.Width, pixels.Height), PixelFormat.Bgra8888);
        for (int y = 0; y < pixels.Height; y++)
            pixels.GetPixelSpan().Slice(y * pixels.RowBytes, pixels.Width * 4).CopyTo(bmp.GetRow(y));
        var prior = _frame;
        _frame = bmp;
        _source = ImageSource.FromBitmap(bmp);
        FramesPresented++;
        Invalidate();
        if (prior != null) Root!.RequestAfterLayout(prior.Dispose);
        _timer = Root!.Clock!.Schedule(TimeSpan.FromMilliseconds(delay), Advance);
    }

    protected override Node Build()
    {
        CheckCache();
        bool group = _node == null ? isGroup : _cover.Actual is AddonGroup;
        Node image = _source == null
            ? new Div
            {
                Class = "fa-cover-empty",
                Children = { FireAxeIcons.Cell(group ? FireAxeIcons.Folder : FireAxeIcons.Question, animated ? 140 : edge,
                    group ? "fa-cell-normal" : "fa-cell-muted") }
            }
            : new Image { Class = "fa-cover-image", Source = _source, Width = edge, Height = edge };
        if (!_tile) return image;
        var wrap = new Div { Class = "fa-tile-cover-wrap", Children = { image } };
        if (_badge && _cover.Actual is WorkshopVpkAddon || group && _cover.Image != null)
            wrap.Children.Add(new Div { Class = "fa-tile-source-badge", Children =
                { FireAxeIcons.Cell(group ? FireAxeIcons.Folder : FireAxeIcons.Steam, 14, "fa-cell-normal") } });
        return wrap;
    }

    protected override void OnUnmount()
    {
        if (_node != null)
        {
            cache.Changed -= CacheChanged;
            Unobserve(_node);
            if (_observedSource != null) Unobserve(_observedSource);
            _observedSource = null;
        }
        if (animated && Root?.Host is { } host)
        {
            host.WindowActivated -= Activated;
            host.WindowStateChanged -= StateChanged;
        }
        Stop();
    }

    private void Stop()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        _timer?.Dispose();
        _timer = null;
        if (!_decoding) _decoder?.Dispose();
        _decoding = false;
        _decoder = null;
        _frame?.Dispose();
        _frame = null;
        _entry?.Release();
        _entry = null;
        _checked = false;
        _source = null;
    }
}
