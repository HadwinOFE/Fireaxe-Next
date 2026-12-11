using System;
using System.Net;

namespace FireAxe;

public class DownloadServiceSettings
{
    public IWebProxy? Proxy { get; init; } = null;

    public int MaxThreads { get; init; } = 4;

    public int MaxConcurrentDownloads { get; init; } = 4;

    public long BlockSizeBytes { get; init; } = 5 * 1024 * 1024;
}
