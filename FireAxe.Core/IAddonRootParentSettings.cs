using System;

namespace FireAxe;

public interface IAddonRootParentSettings
{
    bool IsAutoEnableDependenciesOnCheck => true;

    bool IsAutoUpdateWorkshopItem { get; }

    bool IsAutoDownloadOnCheck { get; }

    string SteamApiKey { get; }

    VpkAddonConflictCheckSettings VpkAddonConflictCheckSettings { get; }
}
