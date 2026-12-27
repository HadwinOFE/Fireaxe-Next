using Newtonsoft.Json;
using Serilog;
using SteamDatabase.ValvePak;
using System;
using System.IO;
using System.Net;

namespace FireAxe;

// B3 scan/apply split for the workshop download check. The scanner works
// purely on a snapshot taken on the calling thread: it reads the meta info
// file, fetches fresh details, downloads the preview image and (when the
// decision says so) the VPK itself, and produces an immutable outcome.
// It never touches the live node: problems, the details cache, tags,
// CurrentVpkFileName and the auto-rename are all applied afterwards by
// WorkshopVpkAddon.ApplyWorkshopCheckOutcome on the root task scheduler,
// with the rename last (after the download decision has landed).
//
// The few moments that must interact with the live node mid-scan go
// through WorkshopCheckScanHooks: releasing/reacquiring the move block
// around the long network fetches (so the user can still rename/move the
// node then, exactly as before the split) and publishing the download
// item while a download runs. A hook returning null/true means the node
// is gone and the scan aborts with a null outcome.

internal sealed record WorkshopCheckSnapshot(
    ulong PublishedFileId,
    string DirPath,
    string MetaInfoPath,
    string ImageCacheFilePath,
    PublishedFileDetails? CachedDetails,
    bool IsAutoUpdateActually,
    bool IsAutoDownloadOnCheck,
    bool ForceDownload,
    bool RequestAutoSetName,
    bool RequestApplyTagsFromWorkshop);

internal enum WorkshopDownloadProblemAction
{
    // Leave the download problems as they are (details unavailable).
    None,
    // Check-only mode: report download-required / update-available.
    CheckOnly,
    // Download succeeded, or none was needed: clear download problems.
    Clear,
    // Download failed: report the failure.
    Failed,
}

internal sealed record WorkshopCheckDecision(
    bool NeedDownload,
    bool UpdateAvailable,
    bool FileMissing,
    bool ShouldDownload,
    bool IsCheckOnly);

internal sealed record WorkshopCheckOutcome(
    string FinalDirPath,
    PublishedFileDetails? FreshDetails,
    PublishedFileDetails? EffectiveDetails,
    bool InvalidPublishedFileId,
    WorkshopVpkMetaInfo? MetaInfo,
    WorkshopCheckDecision? Decision,
    WorkshopDownloadProblemAction DownloadProblemAction,
    string? FailedDownloadUrl,
    string? FailedDownloadFilePath,
    Exception? FailedDownloadException,
    NetworkError? DetailsFailureReason = null,
    HttpStatusCode? DetailsFailureStatus = null,
    WorkshopFailureStage? DetailsFailureStage = null,
    WorkshopMetadataFailureKind? DetailsFailureKind = null,
    bool LocalFileCommitted = false);

internal sealed class WorkshopCheckScanHooks
{
    // Fetches fresh details without writing the node's details cache;
    // the cache write happens in the apply phase. Injected by the node so
    // the in-flight fetch deduplication is preserved.
    public required Func<Task<GetPublishedFileDetailsResult>> FetchDetailsAsync { get; init; }

    // Release the move block before a long network fetch. Returns true
    // when the node is no longer valid and the scan must abort.
    public Func<Task<bool>>? ReleaseMoveBlockAsync { get; init; }

    // Reacquire the move block after a fetch; returns the node's current
    // directory path (it may have been renamed meanwhile), or null when
    // the node is no longer valid and the scan must abort.
    public Func<Task<string?>>? AcquireMoveBlockAsync { get; init; }

    // Publish/clear the running download item. Returns true when the
    // node is no longer valid and the scan must abort.
    public Func<IDownloadItem?, Task<bool>>? SetDownloadItemAsync { get; init; }
}

internal sealed class NonVpkArchiveRecord
{
    public required ulong PublishedFileId { get; init; }

    public required ulong TimeUpdated { get; init; }

    public required string FileName { get; init; }

    public required string ArchiveFormat { get; init; }

    public string? Url { get; init; }
}

internal static class WorkshopCheckScanner
{
    // Pure download-decision computation, extracted from the old
    // RunDownloadCheckTask so the whole matrix is unit-testable.
    internal static WorkshopCheckDecision Decide(
        WorkshopVpkMetaInfo? metaInfo,
        ulong publishedFileId,
        ulong detailsTimeUpdated,
        bool currentFileExists,
        bool isAutoUpdateActually,
        bool forceDownload,
        bool isAutoDownloadOnCheck,
        bool isCollection = false)
    {
        // A collection has no file to download (upstream issue #4).
        if (isCollection)
        {
            return new WorkshopCheckDecision(false, false, false, false, false);
        }

        bool needDownload = false;
        bool updateAvailable = false;
        bool fileMissing = false;

        if (metaInfo is null)
        {
            needDownload = true;
            fileMissing = true;
        }
        else
        {
            if (metaInfo.PublishedFileId != publishedFileId)
            {
                needDownload = true;
                fileMissing = true;
            }
            // A stale response (or an omitted timestamp, parsed as zero)
            // must not turn an installed version into an update candidate.
            if (detailsTimeUpdated > metaInfo.TimeUpdated)
            {
                updateAvailable = true;
                if (isAutoUpdateActually)
                {
                    needDownload = true;
                }
            }
            if (!currentFileExists)
            {
                needDownload = true;
                fileMissing = true;
            }
        }

        // Only an explicit force request may re-download the same version
        // (e.g. to repair a corrupt local file).
        bool shouldDownload = forceDownload || needDownload;

        // Check-only mode: report the state instead of silently
        // downloading the whole file during a check. Auto-download-on-check
        // only suppresses the report when this check will actually download
        // (shouldDownload); with auto-update off for the item, an available
        // update must still be marked so the update summary prompt can
        // offer it (upstream issue #52).
        bool isCheckOnly = (needDownload || updateAvailable) && !forceDownload && !(isAutoDownloadOnCheck && shouldDownload);

        return new WorkshopCheckDecision(needDownload, updateAvailable, fileMissing, shouldDownload, isCheckOnly);
    }

    // Returns null when the scan aborted because the node went away
    // mid-scan (a hook reported it invalid); the caller then applies
    // nothing, matching the old early returns.
    internal static async Task<WorkshopCheckOutcome?> ScanAsync(
        WorkshopCheckSnapshot snapshot,
        HttpClient? httpClient,
        IDownloadService downloadService,
        WorkshopCheckScanHooks hooks,
        CancellationToken cancellationToken,
        IProxyGenerationProvider? routes = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (routes == null) ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(downloadService);
        ArgumentNullException.ThrowIfNull(hooks);

        string dirPath = snapshot.DirPath;
        string metaInfoPath = snapshot.MetaInfoPath;
        var pfd = snapshot.CachedDetails;
        PublishedFileDetails? freshDetails = null;
        bool invalidPublishedFileId = false;
        bool localFileCommitted = false;
        NetworkError? detailsFailureReason = null;
        HttpStatusCode? detailsFailureStatus = null;
        WorkshopFailureStage? detailsFailureStage = null;
        var downloadProblemAction = WorkshopDownloadProblemAction.None;
        WorkshopCheckDecision? decision = null;
        string? failedDownloadUrl = null;
        string? failedDownloadFilePath = null;
        Exception? failedDownloadException = null;

        Directory.CreateDirectory(dirPath);

        // Try to read the meta info file.
        WorkshopVpkMetaInfo? metaInfo = null;
        if (File.Exists(metaInfoPath))
        {
            try
            {
                metaInfo = JsonConvert.DeserializeObject<WorkshopVpkMetaInfo>(File.ReadAllText(metaInfoPath), WorkshopVpkAddon.s_metaInfoJsonSettings);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Exception occurred during reading meta info file: {FilePath}", metaInfoPath);
            }
        }

        // NOTE: Always fetch fresh details for a check. The cache is a weak
        // reference and may hold data from an earlier check, which would hide
        // workshop updates published in the meantime. If the fresh fetch
        // fails, the cached details (pfd) are used as a fallback.
        if (hooks.ReleaseMoveBlockAsync is not null && await hooks.ReleaseMoveBlockAsync().ConfigureAwait(false))
        {
            return null;
        }
        var result = await hooks.FetchDetailsAsync().ConfigureAwait(false);
        if (hooks.AcquireMoveBlockAsync is not null)
        {
            string? currentDirPath = await hooks.AcquireMoveBlockAsync().ConfigureAwait(false);
            if (currentDirPath is null)
            {
                return null;
            }
            dirPath = currentDirPath;
            metaInfoPath = Path.Join(dirPath, WorkshopVpkAddon.MetaInfoFileName);
        }

        if (result.FailureKind == WorkshopMetadataFailureKind.AccessRestricted)
        {
            pfd = null;
            detailsFailureReason = result.FailureReason;
            detailsFailureStatus = result.FailureStatus ?? HttpStatusCode.Forbidden;
            detailsFailureStage = result.FailureStage ?? WorkshopFailureStage.DetailsApi;
        }
        else if (result.IsSucceeded)
        {
            freshDetails = result.Content;
            pfd = result.FailureKind == WorkshopMetadataFailureKind.PendingDetails ? null : result.Content;
        }
        else if (result.Status == GetPublishedFileDetailsResultStatus.InvalidPublishedFileId)
        {
            pfd = null;
            invalidPublishedFileId = true;
        }
        else
        {
            detailsFailureReason = result.FailureReason;
            detailsFailureStatus = result.FailureStatus;
            detailsFailureStage = result.FailureStage;
        }

        if (routes != null && pfd is { IsCollection: false }
            && (!Uri.TryCreate(pfd.FileUrl, UriKind.Absolute, out var file) || !ConnectionDiagnostics.IsSteamFile(file)))
        {
            pfd = freshDetails = null;
            detailsFailureReason = NetworkError.InvalidContent;
            detailsFailureStage = WorkshopFailureStage.DetailsApi;
        }

        // A transfer owns its exact temporary files. Never prune other, possibly
        // incompatible downloads just because the directory was checked.
        if (pfd is not null)
        {
            string sidecarPath = Path.Join(dirPath, WorkshopVpkAddon.NonVpkArchiveFileName);
            bool currentFileExists = metaInfo?.CurrentFile is { } currentFile
                && WorkshopVpkMetaInfo.IsValidCurrentFileName(currentFile)
                && FileSystemUtils.IsPathUnderDirectory(Path.Join(dirPath, currentFile), dirPath)
                && File.Exists(Path.Join(dirPath, currentFile));
            decision = Decide(
                metaInfo,
                snapshot.PublishedFileId,
                pfd.TimeUpdated,
                currentFileExists,
                snapshot.IsAutoUpdateActually,
                snapshot.ForceDownload,
                snapshot.IsAutoDownloadOnCheck,
                pfd.IsCollection);

            if (!snapshot.ForceDownload && decision.ShouldDownload
                && TryReadRetainedNonVpkArchive(dirPath, sidecarPath, snapshot.PublishedFileId, pfd.TimeUpdated) is { } retained)
            {
                string retainedPath = Path.Join(dirPath, retained.FileName);
                Log.Information("Skipping re-download for published file {PublishedFileId}: retained {ArchiveFormat} archive exists ({FileName}).", snapshot.PublishedFileId, retained.ArchiveFormat, retained.FileName);
                downloadProblemAction = WorkshopDownloadProblemAction.Failed;
                failedDownloadUrl = !string.IsNullOrWhiteSpace(retained.Url) ? retained.Url : pfd.FileUrl;
                failedDownloadFilePath = retainedPath;
                failedDownloadException = new WorkshopNonVpkArchiveException(
                    retained.ArchiveFormat,
                    $"Downloaded file is a {retained.ArchiveFormat} archive, not a valid VPK archive.");
            }
            else if (snapshot.ForceDownload)
            {
                string fileUrlHost = Uri.TryCreate(pfd.FileUrl, UriKind.Absolute, out var fileUrlUri) ? fileUrlUri.Host : "<invalid>";
                Log.Information("Manual download for published file {PublishedFileId}: needDownload={NeedDownload}, updateAvailable={UpdateAvailable}, shouldDownload={ShouldDownload}, fileUrlHost={FileUrlHost}.", snapshot.PublishedFileId, decision.NeedDownload, decision.UpdateAvailable, decision.ShouldDownload, fileUrlHost);
            }

            if (downloadProblemAction == WorkshopDownloadProblemAction.Failed)
            {
                // Retained non-VPK archive already populated the failure state; do not re-download.
            }
            else if (decision.IsCheckOnly)
            {
                // A missing file is labelled "download required"; an
                // update-only item is labelled "update available". The user
                // can download manually, or enable the
                // auto-download-on-check setting.
                downloadProblemAction = WorkshopDownloadProblemAction.CheckOnly;
            }
            else if (decision.ShouldDownload)
            {
                string title = PublishedFileUtils.PrepareTitleForLocalName(pfd.Title);
                string downloadFileName = $"{title}-time_updated-{pfd.TimeUpdated}.vpk";
                downloadFileName = FileSystemUtils.SanitizeFileName(downloadFileName);
                if (downloadFileName == "")
                {
                    downloadFileName = "UNNAMED.vpk";
                }
                downloadFileName = FileSystemUtils.GetUniqueFileName(downloadFileName, dirPath);
                string downloadFilePath = Path.Join(dirPath, downloadFileName);
                string url = pfd.FileUrl;

                using (var download = downloadService.Download(url, downloadFilePath))
                {
                    if (hooks.SetDownloadItemAsync is not null && await hooks.SetDownloadItemAsync(download).ConfigureAwait(false))
                    {
                        return null;
                    }
                    try
                    {
                        await download.WaitAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        download.Cancel();
                        try
                        {
                            await download.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            Log.Warning(ex, "Failed waiting for cancelled download to finish cleanup: {FilePath}", downloadFilePath);
                        }
                        throw;
                    }
                    if (hooks.SetDownloadItemAsync is not null && await hooks.SetDownloadItemAsync(null).ConfigureAwait(false))
                    {
                        return null;
                    }
                    var status = download.Status;
                    Log.Information("Download for published file {PublishedFileId} finished with status {Status}: {FileName}", snapshot.PublishedFileId, status, downloadFileName);
                    if (status == DownloadStatus.Succeeded)
                    {
                        var validationError = ValidateDownloadedVpkFile(downloadFilePath, pfd.FileSize);
                        if (validationError is null)
                        {
                            var committed = WorkshopVpkAddon.CommitDownloadedMetaInfo(dirPath, snapshot.PublishedFileId, pfd.TimeUpdated, downloadFileName);
                            if (committed is not null)
                            {
                                ClearRetainedNonVpkArchive(dirPath, sidecarPath, keepFileName: downloadFileName);
                                metaInfo = committed;
                                localFileCommitted = true;
                                downloadProblemAction = WorkshopDownloadProblemAction.Clear;
                            }
                        }
                        else if (validationError is WorkshopNonVpkArchiveException archiveEx)
                        {
                            Log.Warning(validationError, "Downloaded file for published file {PublishedFileId} is a {ArchiveFormat} archive, keeping raw file in workshop directory: {FilePath}", snapshot.PublishedFileId, archiveEx.ArchiveFormat, downloadFilePath);
                            SaveRetainedNonVpkArchive(dirPath, sidecarPath, new NonVpkArchiveRecord
                            {
                                PublishedFileId = snapshot.PublishedFileId,
                                TimeUpdated = pfd.TimeUpdated,
                                FileName = downloadFileName,
                                ArchiveFormat = archiveEx.ArchiveFormat,
                                Url = url
                            });
                            downloadProblemAction = WorkshopDownloadProblemAction.Failed;
                            failedDownloadUrl = url;
                            failedDownloadFilePath = downloadFilePath;
                            failedDownloadException = archiveEx;
                        }
                        else
                        {
                            Log.Warning(validationError, "Downloaded file for published file {PublishedFileId} failed integrity check: {FilePath}", snapshot.PublishedFileId, downloadFilePath);
                            try
                            {
                                if (File.Exists(downloadFilePath))
                                {
                                    File.Delete(downloadFilePath);
                                }
                            }
                            catch (Exception delEx)
                            {
                                Log.Warning(delEx, "Exception occurred during deleting invalid downloaded file: {FilePath}", downloadFilePath);
                            }
                            downloadProblemAction = WorkshopDownloadProblemAction.Failed;
                            failedDownloadUrl = url;
                            failedDownloadFilePath = downloadFilePath;
                            failedDownloadException = validationError;
                        }
                    }
                    else if (status == DownloadStatus.Cancelled && (decision.FileMissing || decision.UpdateAvailable))
                    {
                        downloadProblemAction = WorkshopDownloadProblemAction.CheckOnly;
                    }
                    else if (status == DownloadStatus.Failed)
                    {
                        Log.Warning(download.Exception, "Download for published file {PublishedFileId} failed: {FilePath}", snapshot.PublishedFileId, downloadFilePath);
                        downloadProblemAction = WorkshopDownloadProblemAction.Failed;
                        failedDownloadUrl = url;
                        failedDownloadFilePath = downloadFilePath;
                        failedDownloadException = download.Exception;
                    }
                }
            }
            else
            {

                downloadProblemAction = WorkshopDownloadProblemAction.Clear;
            }
        }

        return new WorkshopCheckOutcome(
            dirPath,
            freshDetails,
            pfd,
            invalidPublishedFileId,
            metaInfo,
            decision,
            downloadProblemAction,
            failedDownloadUrl,
            failedDownloadFilePath,
            failedDownloadException,
            detailsFailureReason,
            detailsFailureStatus,
            detailsFailureStage, result.FailureKind, localFileCommitted);
    }

    internal static Exception? ValidateDownloadedVpkFile(string filePath, ulong? expectedFileSize)
    {
        if (!File.Exists(filePath))
        {
            return new FileNotFoundException("Downloaded VPK file is missing.", filePath);
        }
        long actualSize = new FileInfo(filePath).Length;
        if (actualSize <= 0)
        {
            return new InvalidDataException("Downloaded VPK file is empty.");
        }
        if (expectedFileSize is > 0 && (ulong)actualSize != expectedFileSize.Value)
        {
            return new InvalidDataException($"Downloaded VPK size mismatch (expected {expectedFileSize.Value} bytes, actual {actualSize} bytes).");
        }
        try
        {
            using var pak = new Package();
            pak.Read(filePath);
            if (pak.Entries is null)
            {
                return new InvalidDataException("Downloaded VPK directory has no entries table.");
            }
        }
        catch (Exception ex)
        {
            if (DetectArchiveFormat(filePath) is { } archiveFormat)
            {
                return new WorkshopNonVpkArchiveException(
                    archiveFormat,
                    $"Downloaded file is a {archiveFormat} archive, not a valid VPK archive.",
                    ex);
            }
            return new InvalidDataException("Downloaded file is not a valid VPK archive.", ex);
        }
        return null;
    }

    internal static NonVpkArchiveRecord? TryReadRetainedNonVpkArchive(
        string dirPath,
        string sidecarPath,
        ulong publishedFileId,
        ulong detailsTimeUpdated)
    {
        if (!File.Exists(sidecarPath))
        {
            return null;
        }
        try
        {
            var record = JsonConvert.DeserializeObject<NonVpkArchiveRecord>(
                File.ReadAllText(sidecarPath),
                WorkshopVpkAddon.s_metaInfoJsonSettings);
            if (record is null
                || record.PublishedFileId != publishedFileId
                || record.TimeUpdated < detailsTimeUpdated
                || !WorkshopVpkMetaInfo.IsValidCurrentFileName(record.FileName))
            {
                return null;
            }
            string filePath = Path.Join(dirPath, record.FileName);
            if (!FileSystemUtils.IsPathUnderDirectory(filePath, dirPath) || !File.Exists(filePath))
            {
                return null;
            }
            if (DetectArchiveFormat(filePath) is not { } format)
            {
                return null;
            }
            return new NonVpkArchiveRecord
            {
                PublishedFileId = record.PublishedFileId,
                TimeUpdated = record.TimeUpdated,
                FileName = record.FileName,
                ArchiveFormat = format,
                Url = record.Url
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Debug(ex, "Unable to read non-VPK archive marker: {FilePath}", sidecarPath);
            return null;
        }
    }

    private static void SaveRetainedNonVpkArchive(string dirPath, string sidecarPath, NonVpkArchiveRecord record)
    {
        ClearRetainedNonVpkArchive(dirPath, sidecarPath, keepFileName: record.FileName);
        string tempPath = sidecarPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, JsonConvert.SerializeObject(record, WorkshopVpkAddon.s_metaInfoJsonSettings));
            File.Move(tempPath, sidecarPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "Unable to write non-VPK archive marker: {FilePath}", sidecarPath);
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
        }
    }

    private static void ClearRetainedNonVpkArchive(string dirPath, string sidecarPath, string? keepFileName)
    {
        if (!File.Exists(sidecarPath))
        {
            return;
        }
        try
        {
            var old = JsonConvert.DeserializeObject<NonVpkArchiveRecord>(
                File.ReadAllText(sidecarPath),
                WorkshopVpkAddon.s_metaInfoJsonSettings);
            if (old?.FileName is { } oldName
                && WorkshopVpkMetaInfo.IsValidCurrentFileName(oldName)
                && !string.Equals(oldName, keepFileName, StringComparison.OrdinalIgnoreCase))
            {
                string oldPath = Path.Join(dirPath, oldName);
                if (FileSystemUtils.IsPathUnderDirectory(oldPath, dirPath) && File.Exists(oldPath))
                {
                    File.Delete(oldPath);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Debug(ex, "Unable to clean up old retained non-VPK file from marker: {FilePath}", sidecarPath);
        }
        try
        {
            File.Delete(sidecarPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Debug(ex, "Unable to delete non-VPK archive marker: {FilePath}", sidecarPath);
        }
    }

    internal static string? DetectArchiveFormat(string filePath)
    {
        try
        {
            using var stream = File.OpenRead(filePath);
            Span<byte> header = stackalloc byte[8];
            int length = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            ReadOnlySpan<byte> span = header[..length];
            if (span is [0x50, 0x4B, 0x03, 0x04, ..]
                or [0x50, 0x4B, 0x05, 0x06, ..]
                or [0x50, 0x4B, 0x07, 0x08, ..])
            {
                return "ZIP";
            }
            if (span is [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C, ..])
            {
                return "7Z";
            }
            if (span is [0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, ..])
            {
                return "RAR";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Debug(ex, "Unable to inspect archive header for downloaded file: {FilePath}", filePath);
        }
        return null;
    }
}
