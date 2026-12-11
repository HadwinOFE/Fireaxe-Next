using System;

namespace FireAxe;

public sealed class AddonListCorruptedException : Exception
{
    public AddonListCorruptedException(string addonListPath, string? backupPath, Exception innerException)
        : base($"Failed to parse addonlist.txt at \"{addonListPath}\".", innerException)
    {
        AddonListPath = addonListPath;
        BackupPath = backupPath;
    }

    public string AddonListPath { get; }

    public string? BackupPath { get; }
}
