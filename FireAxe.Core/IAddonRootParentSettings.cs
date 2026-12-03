using System;

namespace FireAxe;

public interface IAddonRootParentSettings
{
    bool IsAutoUpdateWorkshopItem { get; }

    bool IsAutoDownloadOnCheck { get; }

    string SteamApiKey { get; }

    VpkAddonConflictCheckSettings VpkAddonConflictCheckSettings { get; }
}
