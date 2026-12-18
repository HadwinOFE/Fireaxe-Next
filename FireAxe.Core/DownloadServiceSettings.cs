using System;

namespace FireAxe;

public class DownloadServiceSettings
{
    public int MaxThreads { get; init; } = 4;

    public int MaxConcurrentDownloads { get; init; } = 4;

    public long BlockSizeBytes { get; init; } = 5 * 1024 * 1024;
}
