using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Downloader.Serializer;
using Serilog;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FireAxe;

// Never deserialize the old DownloadPackage (it includes paths, URLs and storage).
public sealed record ResumeRecord(int Version, string Identity, long Length, string? ETag)
{
    internal static string Stage(string path) => path + ".pending";
    internal static string Partial(string path) => Stage(path) + IDownloadService.DownloadingFileExtension;
    private static string Manifest(string path) => path + IDownloadService.DownloadInfoFileExtension;

    internal static ResumeRecord Create(string path, Uri uri, long length, string? tag)
        => new(1, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            Path.GetFileName(path) + "\n" + uri.AbsoluteUri))), length, tag);

    internal void Save(string path) => FileSystemUtils.AtomicWriteAllText(Manifest(path), JsonSerializer.Serialize(this, ResumeJson.Default.ResumeRecord));

    internal static ResumeRecord? Load(string path, Uri uri)
    {
        string manifest = Manifest(path);
        string partial = Partial(path);
        if (File.Exists(path + IDownloadService.DownloadingFileExtension) || File.Exists(Stage(path))
            || !File.Exists(manifest) || !File.Exists(partial))
        {
            if (TempFiles(path).Any(File.Exists)) Quarantine(path);
            return null;
        }
        try
        {
            if (new FileInfo(manifest).Length is > 4096 or 0) throw new InvalidDataException();
            var record = JsonSerializer.Deserialize(File.ReadAllText(manifest), ResumeJson.Default.ResumeRecord);
            if (record is not { Length: > 0 and <= DownloaderTransport.MaxDownloadBytes, ETag: { Length: > 0 } } ||
                record != Create(path, uri, record.Length, record.ETag) || !record.ValidTail(partial))
                throw new InvalidDataException();
            return record;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or ArgumentException)
        {
            Quarantine(path);
            return null;
        }
    }

    // Downloader 7 appends a length-prefixed PackageInfo at the remote file size.
    // Validate before Downloader gets permission to reopen or discard the partial.
    private bool ValidTail(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
        using var file = File.OpenRead(path);
        long tail = file.Length - Length;
        if (tail is <= 8 or > 4 * 1024 * 1024) return false;
        file.Position = Length;
        Span<byte> prefix = stackalloc byte[8];
        file.ReadExactly(prefix);
        long size = BinaryPrimitives.ReadInt64LittleEndian(prefix);
        if (size <= 0 || size > tail - 8) return false;
        var bytes = new byte[size];
        file.ReadExactly(bytes);
        var info = new JsonBinarySerializer().Deserialize(bytes);
        if (info == null || info.ETag != ETag || info.TotalFileSize != Length || info.Chunks is not { Length: > 0 }) return false;
        long next = 0;
        foreach (var chunk in info.Chunks)
        {
            if (chunk == null || chunk.Start != next || chunk.End < next || chunk.End >= Length
                || chunk.Position < 0 || chunk.Position > chunk.End - next + 1) return false;
            next = chunk.End + 1;
        }
        return next == Length;
    }

    internal static void Complete(string path)
    {
        try { File.Delete(Manifest(path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "Failed to delete completed download manifest {FilePath}", Manifest(path));
        }
    }

    public static bool IsDownloadTempFileName(string fileName)
    {
        var extension = Path.GetExtension(fileName);
        if (extension.StartsWith(".old-", StringComparison.OrdinalIgnoreCase) && extension.Length > 5)
            extension = Path.GetExtension(fileName[..^extension.Length]);
        return extension.Equals(IDownloadService.DownloadingFileExtension, StringComparison.OrdinalIgnoreCase)
            || extension.Equals(IDownloadService.DownloadInfoFileExtension, StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".pending", StringComparison.OrdinalIgnoreCase);
    }

    public static IEnumerable<string> TempFiles(string path)
        => [path + IDownloadService.DownloadingFileExtension, Partial(path), Stage(path), Manifest(path)];

    internal static void DeleteTempFiles(string path)
    {
        foreach (string file in TempFiles(path))
        {
            try { File.Delete(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warning(ex, "Failed to delete download temporary file {FilePath}", file);
            }
        }
    }

    internal static void Quarantine(string path)
    {
        foreach (string file in TempFiles(path))
        {
            try { File.Delete(file); }
            catch (DirectoryNotFoundException) { }
            catch (UnauthorizedAccessException ex)
            {
                throw new IOException($"Cannot remove download temporary file {file}.", ex);
            }
        }
    }
}

[JsonSerializable(typeof(ResumeRecord))]
internal sealed partial class ResumeJson : JsonSerializerContext { }
