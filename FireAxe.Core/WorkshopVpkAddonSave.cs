using System;

namespace FireAxe;

public class WorkshopVpkAddonSave : VpkAddonSave
{
    public override Type TargetType => typeof(WorkshopVpkAddon);

    public ulong? PublishedFileId { get; set; }

    public ulong? DependenciesUnverifiedVersion { get; set; }
    public ulong? DependenciesVerifiedVersion { get; set; }
    public WorkshopDependencyVerificationReason? DependenciesVerificationReason { get; set; }

    public bool? IsAutoUpdate { get; set; } = null;

    // Workshop version (TimeUpdated) whose update the user chose to ignore
    // in the update summary prompt; null when nothing is ignored. Missing
    // in older saves, which deserialize as null.
    public ulong? IgnoredUpdateTimeUpdated { get; set; } = null;

    // for backward compatibility
    public string? AutoUpdateStrategy
    {
        set
        {
            if (value == "Enabled")
            {
                IsAutoUpdate = true;
            }
            else if (value == "Disabled")
            {
                IsAutoUpdate = false;
            }
            else
            {
                IsAutoUpdate = null;
            }
        }
    }

    public bool RequestAutoSetName { get; set; } = false;

    public bool RequestApplyTagsFromWorkshop { get; set; } = true;
}
