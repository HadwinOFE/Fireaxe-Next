using Serilog;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace FireAxe;

public enum AppSelfUpdateBlockReason { None, UnsupportedHostProcess, MissingExecutable, UnwritableDirectory }
public enum AppSelfUpdatePrepareStatus
{
    Ready, RequiresMirrorIntegrityConfirmation, IntegrityCheckFailed, InvalidPackage, DownloadFailed, Cancelled
}

public sealed record AppSelfUpdateProgress(long ReceivedBytes, long? TotalBytes, double BytesPerSecond);
public sealed record AppSelfUpdatePrepareResult(
    AppSelfUpdatePrepareStatus Status,
    string? StagingDirectory = null,
    string? StagedExecutablePath = null,
    string? ExpectedSha256 = null,
    bool IsIntegrityFromOfficialSource = false,
    NetworkError? Error = null,
    string? Message = null);

public static class AppSelfUpdater
{
    private const string Executable = "FireAxeNext.exe";
    private const long MaxBytes = 256L * 1024 * 1024;

    public static bool CanSelfUpdate(string? processPath, out AppSelfUpdateBlockReason reason)
    {
        reason = AppSelfUpdateBlockReason.MissingExecutable;
        if (string.IsNullOrWhiteSpace(processPath) || !File.Exists(processPath)) return false;
        string name = Path.GetFileName(processPath);
        if (!name.Equals(Executable, StringComparison.OrdinalIgnoreCase)
            && !name.Equals("FireAxe.exe", StringComparison.OrdinalIgnoreCase))
        {
            reason = AppSelfUpdateBlockReason.UnsupportedHostProcess;
            return false;
        }
        try
        {
            string directory = Path.GetDirectoryName(Path.GetFullPath(processPath))!;
            using var probe = new FileStream(Path.Join(directory, Path.GetRandomFileName()),
                FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            reason = AppSelfUpdateBlockReason.None;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            reason = AppSelfUpdateBlockReason.UnwritableDirectory;
            return false;
        }
    }

    public static Task<AppSelfUpdatePrepareResult> PrepareUpdateAsync(
        IProxyGenerationProvider routes, AppUpdateCheckResult update, GitHubMirrorMode mirrorMode,
        string? customMirrorPrefix, bool allowMirrorIntegrityFallback, IProgress<AppSelfUpdateProgress>? progress,
        CancellationToken cancellationToken)
        => PrepareUpdateAsync(routes, update, mirrorMode, customMirrorPrefix, allowMirrorIntegrityFallback,
            progress, cancellationToken, null, MaxBytes);

    internal static async Task<AppSelfUpdatePrepareResult> PrepareUpdateAsync(
        IProxyGenerationProvider routes, AppUpdateCheckResult update, GitHubMirrorMode mirrorMode,
        string? customMirrorPrefix, bool allowMirrorIntegrityFallback, IProgress<AppSelfUpdateProgress>? progress,
        CancellationToken cancellationToken, Func<Uri, bool>? targetPolicy, long maxBytes, string? stagingRoot = null)
    {
        string? staging = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool OfficialTarget(Uri uri) => targetPolicy?.Invoke(uri) ?? AppUpdateChannel.IsAllowedTarget(uri, null);
            if (!Uri.TryCreate(update.PackageDownloadUrl, UriKind.Absolute, out var package) || !OfficialTarget(package))
                return new(AppSelfUpdatePrepareStatus.InvalidPackage);

            using var lease = routes.Acquire();
            string? prefix = AppUpdateChannel.ResolveMirrorPrefix(mirrorMode, customMirrorPrefix);
            bool MirrorTarget(Uri uri) => targetPolicy?.Invoke(uri) ?? AppUpdateChannel.IsAllowedTarget(uri, prefix);
            string? expected = update.IsMetadataFromOfficialSource && AppUpdateChecker.IsSha256(update.PackageSha256)
                ? update.PackageSha256!.ToLowerInvariant() : null;
            bool isOfficial = true;
            string filename = Path.GetFileName(package.AbsolutePath);
            if (expected == null && Uri.TryCreate(update.Sha256AssetUrl, UriKind.Absolute, out var checksum)
                && OfficialTarget(checksum))
            {
                // An untrusted release can point at another user's GitHub repository.
                if (update.IsMetadataFromOfficialSource || IsProjectChecksum(checksum, update, filename))
                    expected = await ReadChecksumAsync(lease, checksum, filename, OfficialTarget, cancellationToken)
                        .ConfigureAwait(false);
                if (expected == null && allowMirrorIntegrityFallback)
                {
                    var mirror = AppUpdateChannel.RewriteDownloadUrl(checksum, mirrorMode, customMirrorPrefix);
                    if (mirror != checksum)
                    {
                        expected = await ReadChecksumAsync(lease, mirror, filename, MirrorTarget, cancellationToken)
                            .ConfigureAwait(false);
                    }
                    isOfficial = false;
                }
            }
            if (expected == null)
                return new(allowMirrorIntegrityFallback ? AppSelfUpdatePrepareStatus.IntegrityCheckFailed
                    : AppSelfUpdatePrepareStatus.RequiresMirrorIntegrityConfirmation);

            staging = Path.Join(stagingRoot ?? Path.GetTempPath(), $"FireAxeNext-Update-{Guid.NewGuid():N}");
            Directory.CreateDirectory(staging);
            string zipPath = Path.Join(staging, "package.zip");
            var download = AppUpdateChannel.RewriteDownloadUrl(package, mirrorMode, customMirrorPrefix);
            string actual;
            try
            {
                actual = await DownloadAsync(lease, download, download == package ? OfficialTarget : MirrorTarget,
                    zipPath, maxBytes, progress, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (download != package && !cancellationToken.IsCancellationRequested
                && ex is HttpRequestException or NetworkFailure or OperationCanceledException or HttpIOException)
            {
                Log.Debug("Mirror download failed ({Reason}), retrying directly.", NetworkFailure.Classify(ex).Reason);
                actual = await DownloadAsync(lease, package, OfficialTarget, zipPath, maxBytes, progress,
                    cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                return new(AppSelfUpdatePrepareStatus.IntegrityCheckFailed);
            string executable = Path.Join(staging, Executable);
            await ExtractAsync(zipPath, executable, maxBytes, cancellationToken).ConfigureAwait(false);
            File.Delete(zipPath);
            cancellationToken.ThrowIfCancellationRequested();
            var result = new AppSelfUpdatePrepareResult(AppSelfUpdatePrepareStatus.Ready, staging, executable, expected, isOfficial);
            staging = null; // The caller now owns the staging directory.
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new(AppSelfUpdatePrepareStatus.Cancelled);
        }
        catch (InvalidDataException)
        {
            return new(AppSelfUpdatePrepareStatus.InvalidPackage);
        }
        catch (Exception ex)
        {
            return new(AppSelfUpdatePrepareStatus.DownloadFailed, Error: NetworkFailure.Classify(ex).Reason);
        }
        finally
        {
            for (int attempt = 0; staging != null; attempt++)
            {
                try
                {
                    Directory.Delete(staging, recursive: true);
                    break;
                }
                catch (DirectoryNotFoundException) { break; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (attempt == 2)
                    {
                        Log.Warning("Unable to remove update staging directory.");
                        break;
                    }
                    await Task.Delay(100, CancellationToken.None).ConfigureAwait(false);
                }
            }
        }
    }

    private static bool IsProjectChecksum(Uri uri, AppUpdateCheckResult update, string filename)
    {
        if (update.LatestTagName is not { } tag || !AppVersion.TryParse(tag, out var version)
            || tag.Contains('+') || !uri.IsDefaultPort || uri.Query.Length != 0) return false;
        string rawVersion = tag.TrimStart('v', 'V');
        return (filename == $"FireAxe-Next-{version}-win-x64.zip" || filename == $"FireAxe-Next-{rawVersion}-win-x64.zip")
            && uri.AbsoluteUri.Equals($"https://github.com/HadwinOFE/Fireaxe-Next/releases/download/{tag}/{filename}.sha256",
                StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<string?> ReadChecksumAsync(IProxyLease lease, Uri uri, string filename,
        Func<Uri, bool> policy, CancellationToken token)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            using var response = await AppUpdateChannel.GetAsync(lease, uri, policy, timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(4096, timeout.Token).ConfigureAwait(false);
            string content = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            return AppUpdateChecker.TryParseSha256File(content, filename, out string hash) ? hash : null;
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            Log.Debug("Update checksum unavailable ({Reason}).", NetworkFailure.Classify(ex).Reason);
            return null;
        }
    }

    private static async Task<string> DownloadAsync(IProxyLease lease, Uri target, Func<Uri, bool> policy, string path,
        long limit, IProgress<AppSelfUpdateProgress>? progress, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        var idle = TimeSpan.FromSeconds(30);
        timeout.CancelAfter(idle);
        using var response = await AppUpdateChannel.GetAsync(lease, target, policy, timeout.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        long? length = response.Content.Headers.ContentLength;
        if (length > limit) throw new InvalidDataException();

        await using var body = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var clock = Stopwatch.StartNew();
        long lastReport = 0;
        long received = await CopyBoundedAsync(body, path, limit, timeout.Token, (buffer, total) =>
        {
            timeout.CancelAfter(idle);
            hash.AppendData(buffer.Span);
            if (clock.ElapsedMilliseconds - lastReport < 200) return;
            lastReport = clock.ElapsedMilliseconds;
            Report(total);
        }).ConfigureAwait(false);
        Report(received);
        return Convert.ToHexStringLower(hash.GetHashAndReset());

        void Report(long bytes) => progress?.Report(new(bytes, length, bytes / Math.Max(0.001, clock.Elapsed.TotalSeconds)));
    }

    private static async Task<long> CopyBoundedAsync(Stream source, string destination, long limit, CancellationToken token,
        Action<ReadOnlyMemory<byte>, long>? onWrite = null)
    {
        await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        byte[] buffer = new byte[65536];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
        {
            total += read;
            if (total > limit) throw new InvalidDataException();
            await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
            onWrite?.Invoke(buffer.AsMemory(0, read), total);
        }
        return total;
    }

    private static async Task ExtractAsync(string zipPath, string destination, long limit, CancellationToken token)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        ZipArchiveEntry? executable = null;
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            string name = entry.FullName.Replace('\\', '/');
            string[] parts = name.Split('/');
            if (name.StartsWith('/') || name.Contains(':') || parts.Contains("..")
                || ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000
                || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException();

            string leaf = parts[^1].TrimEnd(' ', '.');
            if (leaf.Equals(Executable, StringComparison.OrdinalIgnoreCase))
            {
                if (executable != null || parts.Length > 2 || parts[0] == "." || parts[^1] != leaf
                    || entry.Length == 0 || entry.Length > limit) throw new InvalidDataException();
                executable = entry;
            }
            else if (Path.GetExtension(leaf).ToLowerInvariant() is ".exe" or ".com" or ".bat" or ".cmd"
                or ".msi" or ".ps1" or ".scr" or ".vbs" or ".js" or ".dll" or ".cpl" or ".hta" or ".pif"
                or ".msix" or ".msp" or ".lnk" or ".wsf" or ".jse" or ".vbe" or ".sh")
                throw new InvalidDataException();
        }
        if (executable == null) throw new InvalidDataException();
        await using var source = await executable.OpenAsync(token).ConfigureAwait(false);
        if (await CopyBoundedAsync(source, destination, limit, token).ConfigureAwait(false) != executable.Length)
            throw new InvalidDataException();
    }

    private const string ApplyScript = """
        param(
            [Parameter(Mandatory=$true)][int]$ParentPid,
            [Parameter(Mandatory=$true)][string]$TargetExe,
            [Parameter(Mandatory=$true)][string]$NewExe,
            [switch]$SkipLaunch
        )
        $ErrorActionPreference = 'Stop'
        if ($ParentPid -gt 0) {
            $timer = [Diagnostics.Stopwatch]::StartNew()
            while (Get-Process -Id $ParentPid -ErrorAction SilentlyContinue) {
                if ($timer.Elapsed.TotalSeconds -ge 30) { exit 2 }
                Start-Sleep -Milliseconds 100
            }
        }
        if (![IO.File]::Exists($NewExe) -or ![IO.File]::Exists($TargetExe)) { exit 1 }
        $backup = $TargetExe + '.bak'
        for ($i = 0; $i -lt 10; $i++) {
            try {
                [IO.File]::Delete($backup)
                [IO.File]::Move($TargetExe, $backup)
                break
            } catch {
                if ($i -eq 9) { exit 3 }
                Start-Sleep -Milliseconds 300
            }
        }
        try {
            [IO.File]::Move($NewExe, $TargetExe)
        } catch {
            [IO.File]::Move($backup, $TargetExe)
            exit 3
        }
        if (!$SkipLaunch) { Start-Process -FilePath $TargetExe }
        try { [IO.File]::Delete($backup) } catch {}
        try { [IO.File]::Delete($PSCommandPath) } catch {}
        try { [IO.Directory]::Delete($PSScriptRoot) } catch {}
        exit 0
        """;

    public static string WriteApplyScript(string stagingDirectory)
    {
        string script = Path.Combine(stagingDirectory, "apply-update.ps1");
        File.WriteAllText(script, ApplyScript, new UTF8Encoding(false));
        return script;
    }

    public static void LaunchApplyScript(int parentPid, string targetExePath, AppSelfUpdatePrepareResult prepared,
        bool skipLaunch = false)
    {
        using var process = Process.Start(CreateApplyStartInfo(parentPid, targetExePath, prepared, skipLaunch))
            ?? throw new InvalidOperationException("Cannot start update script.");
    }

    internal static ProcessStartInfo CreateApplyStartInfo(int parentPid, string targetExePath,
        AppSelfUpdatePrepareResult prepared, bool skipLaunch)
    {
        if (prepared.Status != AppSelfUpdatePrepareStatus.Ready || prepared.StagingDirectory == null
            || prepared.StagedExecutablePath == null) throw new InvalidOperationException("Update has not been prepared.");
        var start = new ProcessStartInfo(Path.Join(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList =
            {
                "-NoProfile", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden",
                "-File", WriteApplyScript(prepared.StagingDirectory),
                "-ParentPid", parentPid.ToString(CultureInfo.InvariantCulture),
                "-TargetExe", targetExePath, "-NewExe", prepared.StagedExecutablePath
            }
        };
        if (skipLaunch) start.ArgumentList.Add("-SkipLaunch");
        return start;
    }
}
