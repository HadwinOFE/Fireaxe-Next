using System;
using System.IO;

namespace FireAxe;

public class WorkshopVpkMetaInfo
{
    public required ulong PublishedFileId { get; init; }

    public required ulong TimeUpdated { get; init; }

    public bool? DependenciesUnverified { get; set; }
    public ulong? DependenciesUnverifiedVersion { get; set; }
    public ulong? DependenciesVerifiedVersion { get; set; }
    public WorkshopDependencyVerificationReason? DependenciesVerificationReason { get; set; }

    public required string CurrentFile 
    { 
        get; 
        init
        {
            if (!IsValidCurrentFileName(value))
            {
                throw new ArgumentException("CurrentFile must be a valid .vpk file name without directory segments.", nameof(value));
            }
            field = value;
        }
    }

    public static bool IsValidCurrentFileName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }
        if (value == "." || value == ".." || value.EndsWith(' ') || value.EndsWith('.'))
        {
            return false;
        }
        var invalidChars = Path.GetInvalidFileNameChars();
        foreach (char c in value)
        {
            if (c == '/' || c == '\\' || c == ':' || c < 0x20 || Array.IndexOf(invalidChars, c) >= 0)
            {
                return false;
            }
        }
        if (Path.GetFileName(value) != value)
        {
            return false;
        }
        return value.Length > ".vpk".Length && value.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase);
    }
}
