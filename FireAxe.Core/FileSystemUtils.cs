using System;
using System.Collections.Frozen;
using System.Runtime.InteropServices;
using System.Text;
using Serilog;

namespace FireAxe;

public static class FileSystemUtils
{
    private static readonly FrozenSet<char> s_invalidPathChars = FrozenSet.ToFrozenSet(Path.GetInvalidPathChars());

    private const int FO_DELETE = 0x0003;
    private const int FOF_ALLOWUNDO = 0x0040;           // Preserve undo information, if possible. 
    private const int FOF_NOCONFIRMATION = 0x0010;      // Show no confirmation dialog box to the user

    // Struct which contains information that the SHFileOperation function uses to perform file operations. 
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        [MarshalAs(UnmanagedType.U4)]
        public int wFunc;
        public string pFrom;
        public string pTo;
        public short fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Auto)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT FileOp);

    public static void MoveToRecycleBin(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (OperatingSystem.IsWindows())
        {
            var fileop = new SHFILEOPSTRUCT();
            fileop.wFunc = FO_DELETE;
            fileop.pFrom = path + '\0' + '\0';
            fileop.fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION;
            var result = SHFileOperation(ref fileop);
            if (fileop.fAnyOperationsAborted)
                throw new IOException($"Moving \"{path}\" to the Recycle Bin was cancelled.");
            if (result != 0)
            {
                throw new IOException($"Failed to move the file \"{path}\" to Recycle Bin. Error code: {result}");
            }
        }
        else
        {
            Delete(path);
        }
    }

    public static void Delete(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (File.Exists(path))
        {
            File.Delete(path);
        }
        else if (Directory.Exists(path))
        {
            Directory.Delete(path, true);
        }
    }

    public static void Move(string sourcePath, string targetPath)
    {
        ArgumentNullException.ThrowIfNull(sourcePath);
        ArgumentNullException.ThrowIfNull(targetPath);

        if (IsSamePath(sourcePath, targetPath))
        {
            return;
        }
        
        Directory.Move(sourcePath, targetPath);
    }

    public static bool Exists(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        return File.Exists(path) || Directory.Exists(path);
    }

    public static bool IsValidPath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        foreach (char c in path)
        {
            if (s_invalidPathChars.Contains(c))
            {
                return false;
            }
        }

        return true;
    }

    public static void ThrowIfPathInvalid(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (!IsValidPath(path))
        {
            throw new InvalidFilePathException(path);
        }
    }

    public static string GetUniqueFileName(string name, string dirPath)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(dirPath);

        if (!Exists(Path.Join(dirPath, name)))
        {
            return name;
        }
        string extension = Path.GetExtension(name);
        string nameNoExt = Path.GetFileNameWithoutExtension(name);
        int i = 1;
        while (true)
        {
            string nameTry = nameNoExt + $"({i})" + extension;
            if (!Exists(Path.Join(dirPath, nameTry)))
            {
                return nameTry;
            }
            checked
            {
                i++;
            }
        }
    }

    public static string GetUniquePath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        path = Path.GetFullPath(path);
        var dirPath = Path.GetDirectoryName(path) ?? throw new IOException("Failed to get the directory path.");
        var name = Path.GetFileName(path);
        var newName = GetUniqueFileName(name, dirPath);
        if (newName != name)
        {
            path = Path.Join(dirPath, newName);
        }
        return path;
    }

    private static readonly FrozenSet<char> s_reservedFileNameChars = FrozenSet.ToFrozenSet(['/', '?', '<', '>', '\\', ':', '*', '|', '"']);
    private static readonly FrozenSet<string> s_reservedUppercaseFileNames = FrozenSet.ToFrozenSet(["CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"]);

    // may return empty string
    public static string SanitizeFileName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        var chars = new char[name.Length];
        int writePos = 0;
        bool checkStart = true;

        foreach (char c in name)
        {
            int cInt = c;

            // starting spaces
            if (checkStart)
            {
                if (c == ' ')
                {
                    continue;
                }
                else
                {
                    checkStart = false;
                }
            }

            // control characters
            if ((cInt >= 0x00 && cInt <= 0x1f) || (cInt >= 0x80 && cInt <= 0x9f))
            {
                continue;
            }
            
            // reserved characters
            if (s_reservedFileNameChars.Contains(c))
            {
                continue;
            }

            chars[writePos] = c;
            writePos++;
        }

        // trailing periods and spaces
        while (writePos > 0)
        {
            char c = chars[writePos - 1];
            if (c == '.' || c == ' ')
            {
                writePos--;
            }
            else
            {
                break;
            }
        }

        string result = new string(chars.AsSpan(0, writePos));
        // reserved file name
        if (s_reservedUppercaseFileNames.Contains(result.ToUpperInvariant()))
        {
            result = "";
        }

        return result;
    }

    public static string NormalizePath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        return path.Replace('\\', '/');
    }

    public static bool IsSamePath(string path1, string path2)
    {
        ArgumentNullException.ThrowIfNull(path1);
        ArgumentNullException.ThrowIfNull(path2);

        return NormalizePath(path1) == NormalizePath(path2);
    }

    public static string GetFullAndNormalizedPath(string path) => NormalizePath(Path.GetFullPath(path));

    internal static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>
    /// Writes the text atomically: temp file in the same directory, flush to disk, then replace the target.
    /// A crash mid-write leaves the previous file intact.
    /// </summary>
    public static void AtomicWriteAllText(string path, string content)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(content);

        string fullPath = Path.GetFullPath(path);
        string dirPath = Path.GetDirectoryName(fullPath) ?? throw new IOException($"Failed to determine parent directory for \"{fullPath}\".");
        Directory.CreateDirectory(dirPath);
        string tempPath = Path.Join(dirPath, $"{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        try
        {
            using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var writer = new StreamWriter(fs, utf8NoBom, 4096, leaveOpen: true))
                {
                    writer.Write(content);
                    writer.Flush();
                }
                fs.Flush(flushToDisk: true);
            }
            MoveWithRetry(tempPath, fullPath);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // best-effort temp cleanup
            }
            throw;
        }
    }

    private static void MoveWithRetry(string tempPath, string fullPath)
    {
        int[] delaysMs = [15, 40];
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(tempPath, fullPath, overwrite: true);
                return;
            }
            catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && attempt < delaysMs.Length)
            {
                Thread.Sleep(delaysMs[attempt]);
            }
        }
    }

    public static bool IsValidRelativeSubPath(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || !IsValidPath(relativePath))
        {
            return false;
        }
        if (Path.IsPathRooted(relativePath) || relativePath.Contains(':') || relativePath[0] == '/' || relativePath[0] == '\\')
        {
            return false;
        }
        int depth = 0;
        foreach (var segment in relativePath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
            {
                continue;
            }
            if (segment == "..")
            {
                depth--;
                if (depth < 0)
                {
                    return false;
                }
                continue;
            }
            depth++;
        }
        return depth > 0;
    }

    public static void EnsureValidRelativeSubPath(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);

        if (!IsValidRelativeSubPath(relativePath))
        {
            throw new FileOutOfAddonRootException(relativePath);
        }
    }

    public static bool IsPathUnderDirectory(string candidatePath, string baseDirectoryPath)
    {
        ArgumentNullException.ThrowIfNull(candidatePath);
        ArgumentNullException.ThrowIfNull(baseDirectoryPath);

        if (!IsValidPath(candidatePath) || !IsValidPath(baseDirectoryPath))
        {
            return false;
        }
        string fullBase = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDirectoryPath)) + Path.DirectorySeparatorChar;
        string fullCandidate = Path.GetFullPath(candidatePath);
        return fullCandidate.StartsWith(fullBase, PathComparison) && fullCandidate.Length > fullBase.Length;
    }

    public static void EnsurePathUnderDirectory(string candidatePath, string baseDirectoryPath)
    {
        if (!IsPathUnderDirectory(candidatePath, baseDirectoryPath))
        {
            throw new FileOutOfAddonRootException(candidatePath);
        }
    }

    /// <summary>
    /// Copies the source file to desiredTargetFilePath unless a file matching dedupSearchPattern in the
    /// same directory already has identical bytes (then that file is returned). Never throws.
    /// </summary>
    public static string? TryQuarantineFile(string sourceFilePath, string desiredTargetFilePath, string dedupSearchPattern)
    {
        try
        {
            if (!File.Exists(sourceFilePath))
            {
                return null;
            }
            string targetDir = Path.GetDirectoryName(Path.GetFullPath(desiredTargetFilePath))!;
            Directory.CreateDirectory(targetDir);
            var sourceBytes = File.ReadAllBytes(sourceFilePath);
            foreach (var existing in Directory.EnumerateFiles(targetDir, dedupSearchPattern))
            {
                var info = new FileInfo(existing);
                if (info.Length == sourceBytes.Length && File.ReadAllBytes(existing).AsSpan().SequenceEqual(sourceBytes))
                {
                    return existing;
                }
            }
            string dest = GetUniquePath(desiredTargetFilePath);
            File.Copy(sourceFilePath, dest, overwrite: false);
            return dest;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Exception occurred during quarantining the file: {FilePath}", sourceFilePath);
            return null;
        }
    }

    public static bool IsDirectoryEmpty(string dirPath)
    {
        ArgumentNullException.ThrowIfNull(dirPath);

        return !Directory.EnumerateFileSystemEntries(dirPath).Any();
    }

    internal const int MaxScanDepth = 64;

    public static bool IsReparsePoint(string path) => CheckReparsePoint(path) == true;

    private static bool? CheckReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "Could not read attributes of {Path}.", path);
            return null;
        }
    }

    // Keep unreadable directories distinct from empty ones. Materialize one
    // level so failures during enumeration are isolated to that directory.
    internal static List<FileSystemInfo>? ReadDirectoryEntries(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (CheckReparsePoint(path) != false) return null;
        try
        {
            var entries = new List<FileSystemInfo>();
            foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos())
            {
                cancellationToken.ThrowIfCancellationRequested();
                entries.Add(entry);
            }
            return entries;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "Skipping unreadable directory {Path}.", path);
            return null;
        }
    }

    internal static bool ShouldScanChild(DirectoryInfo child, int parentDepth)
    {
        if (parentDepth >= MaxScanDepth)
        {
            Log.Warning("Skipping directory beyond scan depth limit: {Path}", child.FullName);
            return false;
        }
        // The entry may have been replaced or removed since enumeration.
        return CheckReparsePoint(child.FullName) == false;
    }

    public static IEnumerable<string> FindEmptyDirectories(string dirPath)
    {
        ArgumentNullException.ThrowIfNull(dirPath);

        var dirQueue = new Queue<(string Path, int Depth)>();
        dirQueue.Enqueue((dirPath, 0));
        while (dirQueue.TryDequeue(out var current))
        {
            var entries = ReadDirectoryEntries(current.Path);
            if (entries is null) continue;
            if (current.Depth > 0 && entries.Count == 0)
            {
                yield return current.Path;
                continue;
            }
            foreach (var child in entries.OfType<DirectoryInfo>())
            {
                if (ShouldScanChild(child, current.Depth))
                    dirQueue.Enqueue((Path.Join(current.Path, child.Name), current.Depth + 1));
            }
        }
    }
}
