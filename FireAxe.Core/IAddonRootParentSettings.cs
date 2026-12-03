using System;

namespace FireAxe;

public interface IAddonRootParentSettings
{
    bool IsAutoUpdateWorkshopItem { get; }

    bool IsAutoDownloadOnCheck { get; }

    VpkAddonConflictCheckSettings VpkAddonConflictCheckSettings { get; }
}
