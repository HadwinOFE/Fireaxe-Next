using System;
using System.Net;

namespace FireAxe;

public class DownloadServiceSettings
{
    public IWebProxy? Proxy { get; init; } = null;

    public int MaxThreads { get; init; } = 8;

    public long BlockSizeBytes { get; init; } = 5 * 1024 * 1024;
}
