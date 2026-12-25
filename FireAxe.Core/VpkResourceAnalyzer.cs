using System.Buffers;
using SteamDatabase.ValvePak;

namespace FireAxe;

public enum VpkResourceScope { EnabledOnly, All }
public enum VpkResourceRiskLevel { Normal, Elevated, High }
public enum VpkResourcePrimaryFactor { None, Vram, Geometry, Disk, Bones }
public record VpkResourceScanProgress(int Completed, int Total);
public record VpkTextureUsage(string Path, int Width, int Height, string Format, int Frames, long Bytes, bool Uncompressed);
public record VpkModelUsage(string Path, long Triangles, int Vertices, int Bones);
public record VpkAssetUsage(long Bytes, int Count);
public record VpkResourceTarget(VpkAddon Addon, string? Path, AddonNode[] Entries);
public record VpkResourceCompositeBreakdown(int Score, double ExactScore, int VramPoints, int GeometryPoints,
    int DiskPoints, int BonePoints, int TextureRiskBonus, VpkResourcePrimaryFactor PrimaryFactor);

public sealed class VpkResourceUsage
{
    public VpkAssetUsage[] Assets { get; } = Enumerable.Repeat(new VpkAssetUsage(0, 0), 6).ToArray();
    public bool IsMapAddon { get; internal set; }
    public bool Failed { get; internal set; }
    public long DiskSizeBytes { get; internal set; }
    public int FileCount { get; internal set; }
    public long TotalEstimatedVramBytes { get; internal set; }
    public int TextureCount { get; internal set; }
    public int MaxTextureEdge { get; internal set; }
    public int HighResTextureCount { get; internal set; }
    public int UncompressedTextureCount { get; internal set; }
    public int AnimatedTextureCount { get; internal set; }
    internal bool HighResUncompressed;
    public int ModelCount { get; internal set; }
    public long TotalLod0Triangles { get; internal set; }
    public long MaxModelTriangles { get; internal set; }
    public long TotalLod0Vertices { get; internal set; }
    public int MaxModelVertices { get; internal set; }
    public int MaxBoneCount { get; internal set; }
    private readonly List<VpkTextureUsage> _textures = [];
    private readonly List<VpkModelUsage> _models = [];
    private bool _texturesSorted = true;
    private bool _modelsSorted = true;
    public IReadOnlyList<VpkTextureUsage> Textures
    {
        get
        {
            EnsureTexturesSorted();
            return _textures;
        }
    }
    public IReadOnlyList<VpkModelUsage> Models
    {
        get
        {
            EnsureModelsSorted();
            return _models;
        }
    }
    public IReadOnlyList<VpkTextureUsage> TopTextures
    {
        get
        {
            EnsureTexturesSorted();
            return _textures.Count <= 5 ? _textures : _textures.GetRange(0, 5);
        }
    }
    public IReadOnlyList<VpkModelUsage> TopModels
    {
        get
        {
            EnsureModelsSorted();
            return _models.Count <= 5 ? _models : _models.GetRange(0, 5);
        }
    }
    public VpkResourceCompositeBreakdown Composite
    {
        get
        {
            if (Failed) return new(0, 0, 0, 0, 0, 0, 0, VpkResourcePrimaryFactor.None);
            double vramRaw = 40.0 * TotalEstimatedVramBytes / (128d * 1024 * 1024);
            int bonus = (MaxTextureEdge >= 4096 ? 8 : 0) + (HighResUncompressed ? 8 : 0);
            double vramTotalRaw = vramRaw + bonus;
            double totalTri = TotalLod0Triangles / 250_000.0;
            double peakTri = MaxModelTriangles / 100_000.0;
            double geoRaw = 40.0 * (Math.Max(totalTri, peakTri) + 0.35 * Math.Min(totalTri, peakTri));
            double diskRaw = 12.0 * DiskSizeBytes / (200d * 1024 * 1024);
            double boneRaw = 8.0 * MaxBoneCount / 128.0;
            int vramPts = (int)Math.Round(vramTotalRaw, MidpointRounding.AwayFromZero);
            int geoPts = (int)Math.Round(geoRaw, MidpointRounding.AwayFromZero);
            int diskPts = (int)Math.Round(diskRaw, MidpointRounding.AwayFromZero);
            int bonePts = (int)Math.Round(boneRaw, MidpointRounding.AwayFromZero);
            double exactScore = vramTotalRaw + geoRaw + diskRaw + boneRaw;
            int score = vramPts + geoPts + diskPts + bonePts;
            var primary = VpkResourcePrimaryFactor.None;
            double maxComponent = 0;
            if (vramTotalRaw > maxComponent) { maxComponent = vramTotalRaw; primary = VpkResourcePrimaryFactor.Vram; }
            if (geoRaw > maxComponent) { maxComponent = geoRaw; primary = VpkResourcePrimaryFactor.Geometry; }
            if (diskRaw > maxComponent) { maxComponent = diskRaw; primary = VpkResourcePrimaryFactor.Disk; }
            if (boneRaw > maxComponent) { primary = VpkResourcePrimaryFactor.Bones; }
            return new(score, exactScore, vramPts, geoPts, diskPts, bonePts, bonus, primary);
        }
    }
    public int CompositeScore => Composite.Score;
    public VpkResourceRiskLevel Risk => MaxModelTriangles >= 100000 || TotalLod0Triangles >= 250000 ||
        TotalEstimatedVramBytes >= 128L << 20 || MaxTextureEdge >= 4096 ? VpkResourceRiskLevel.High :
        MaxModelTriangles >= 50000 || TotalLod0Triangles >= 120000 || TotalEstimatedVramBytes >= 64L << 20 ||
        HighResUncompressed || MaxBoneCount >= 128 ? VpkResourceRiskLevel.Elevated : VpkResourceRiskLevel.Normal;

    private void EnsureTexturesSorted()
    {
        if (_texturesSorted) return;
        _textures.Sort((a, b) => a.Bytes == b.Bytes
            ? StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path)
            : b.Bytes.CompareTo(a.Bytes));
        _texturesSorted = true;
    }

    private void EnsureModelsSorted()
    {
        if (_modelsSorted) return;
        _models.Sort((a, b) => a.Triangles != b.Triangles
            ? b.Triangles.CompareTo(a.Triangles)
            : a.Vertices != b.Vertices
                ? b.Vertices.CompareTo(a.Vertices)
                : StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path));
        _modelsSorted = true;
    }

    internal void EnsureSorted()
    {
        EnsureTexturesSorted();
        EnsureModelsSorted();
    }

    internal void Add(VpkTextureUsage texture)
    {
        TextureCount++;
        int edge = Math.Max(texture.Width, texture.Height);
        MaxTextureEdge = Math.Max(edge, MaxTextureEdge);
        if (edge >= 2048) HighResTextureCount++;
        if (texture.Uncompressed) UncompressedTextureCount++;
        HighResUncompressed |= texture.Uncompressed && edge >= 2048;
        if (texture.Frames > 1) AnimatedTextureCount++;
        TotalEstimatedVramBytes += Math.Min(long.MaxValue - TotalEstimatedVramBytes, texture.Bytes);
        _textures.Add(texture);
        _texturesSorted = false;
    }

    internal void Add(VpkModelUsage model)
    {
        ModelCount++;
        TotalLod0Triangles += model.Triangles;
        TotalLod0Vertices += model.Vertices;
        MaxModelTriangles = Math.Max(MaxModelTriangles, model.Triangles);
        MaxModelVertices = Math.Max(MaxModelVertices, model.Vertices);
        MaxBoneCount = Math.Max(MaxBoneCount, model.Bones);
        _models.Add(model);
        _modelsSorted = false;
    }
}

public static class VpkResourceAnalyzer
{
    public static VpkResourceTarget[] Snapshot(AddonRoot root, VpkResourceScope scope)
    {
        var entries = new Dictionary<VpkAddon, List<AddonNode>>();
        foreach (var node in root.Nodes.SelectMany(n => n.GetAllNodesEnabledInHierarchy()))
        {
            if (node.IsPendingDeletion) continue;
            var source = node is RefAddonNode reference ? reference.ActualSourceAddon : node;
            if (source is not VpkAddon { IsPendingDeletion: false } addon) continue;
            if (!entries.TryGetValue(addon, out var list)) entries[addon] = list = [];
            list.Add(node);
        }
        if (scope == VpkResourceScope.All)
            foreach (var addon in root.Nodes.SelectMany(n => n.GetSelfAndDescendantsByDfsPreorder()).OfType<VpkAddon>())
                if (!addon.IsPendingDeletion) entries.TryAdd(addon, []);
        return entries.Where(p => scope == VpkResourceScope.All || File.Exists(p.Key.VpkFilePath))
            .Select(p => new VpkResourceTarget(p.Key, p.Key.VpkFilePath, p.Value.ToArray())).ToArray();
    }

    public static async Task<VpkResourceUsage[]> ScanAsync(VpkResourceTarget[] targets,
        IProgress<VpkResourceScanProgress>? progress = null, CancellationToken token = default)
    {
        var results = new VpkResourceUsage[targets.Length];
        int completed = 0;
        await Parallel.ForEachAsync(Enumerable.Range(0, targets.Length), new ParallelOptions
        {
            CancellationToken = token, MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 4)
        }, (index, ct) =>
        {
            results[index] = Analyze(targets[index].Path, ct);
            progress?.Report(new(Interlocked.Increment(ref completed), targets.Length));
            return ValueTask.CompletedTask;
        }).ConfigureAwait(false);
        return results;
    }

    private sealed class Parts
    {
        public int Vertices, Bones, Priority = 4;
        public PackageEntry? Vtx;
    }

    internal static long Size(PackageEntry entry) => (long)entry.Length + (entry.SmallData?.Length ?? 0);

    public static VpkResourceUsage Analyze(string? path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var result = new VpkResourceUsage();
        if (path == null) return new() { Failed = true };
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            result.DiskSizeBytes = fs.Length;
            using var pak = new Package();
            pak.SetFileName(path);
            pak.Read(fs);
            long dataBase = (long)pak.HeaderSize + pak.TreeSize;
            bool Read(PackageEntry entry, Span<byte> buffer)
            {
                int copied = Math.Min(buffer.Length, entry.SmallData?.Length ?? 0);
                entry.SmallData.AsSpan(0, copied).CopyTo(buffer);
                if (copied == buffer.Length) return true;
                buffer = buffer[copied..];
                long start = dataBase + entry.Offset;
                if (entry.ArchiveIndex != 0x7fff || entry.Length < buffer.Length || start > fs.Length - buffer.Length)
                    return false;
                fs.Seek(start, SeekOrigin.Begin);
                return fs.ReadAtLeast(buffer, buffer.Length, false) == buffer.Length;
            }

            var models = new Dictionary<string, Parts>(StringComparer.OrdinalIgnoreCase);
            Span<byte> header = stackalloc byte[176];
            foreach (var entry in pak.Entries!.Values.SelectMany(group => group))
            {
                token.ThrowIfCancellationRequested();
                string name = entry.GetFullPath();
                string ext = Path.GetExtension(name).ToLowerInvariant();
                int category = ext switch
                {
                    ".vtf" or ".vmt" => 0,
                    ".mdl" or ".vvd" or ".vtx" or ".phy" or ".ani" => 1,
                    ".wav" or ".mp3" or ".ogg" => 2,
                    ".bsp" or ".nav" or ".ain" => 3,
                    ".nut" or ".txt" or ".res" or ".cfg" or ".vdf" or ".kv" => 4,
                    _ => 5
                };
                var asset = result.Assets[category];
                result.Assets[category] = new(asset.Bytes + Size(entry), asset.Count + 1);
                result.FileCount++;
                result.IsMapAddon |= ext == ".bsp";
                if (ext == ".vtf")
                {
                    int length = (int)Math.Min(80, Size(entry));
                    if (Read(entry, header[..length]) && SourceHeaders.Texture(name, header[..length]) is { } texture)
                        result.Add(texture);
                }
                if (ext is not (".mdl" or ".vvd" or ".vtx")) continue;
                string key = name[..^4];
                int priority = ext != ".vtx" ? 3 : Path.GetExtension(key).ToLowerInvariant() switch
                {
                    ".dx90" => 0, ".dx80" => 1, ".sw" => 2, _ => 3
                };
                if (priority < 3) key = key[..^Path.GetExtension(key).Length];
                if (!models.TryGetValue(key, out var parts)) models[key] = parts = new();
                if (ext == ".mdl" && Read(entry, header)) parts.Bones = SourceHeaders.Bones(header);
                if (ext == ".vvd" && Read(entry, header[..64])) parts.Vertices = SourceHeaders.Vertices(header);
                if (ext == ".vtx" && priority < parts.Priority)
                    (parts.Priority, parts.Vtx) = (priority, entry);
            }
            foreach (var (key, parts) in models)
            {
                token.ThrowIfCancellationRequested();
                long triangles = 0;
                if (parts.Vtx is { } entry && Size(entry) is >= 36 and <= 32 * 1024 * 1024)
                {
                    int size = (int)Size(entry);
                    var buffer = ArrayPool<byte>.Shared.Rent(size);
                    try
                    {
                        if (Read(entry, buffer.AsSpan(0, size)))
                            triangles = SourceHeaders.Triangles(buffer.AsSpan(0, size), token);
                    }
                    finally { ArrayPool<byte>.Shared.Return(buffer); }
                }
                result.Add(new VpkModelUsage(key + ".mdl", triangles, parts.Vertices, parts.Bones));
            }
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            Serilog.Log.Warning(ex, "Could not scan VPK {VpkPath}", path);
            result.Failed = true;
        }
        result.EnsureSorted();
        return result;
    }
}
