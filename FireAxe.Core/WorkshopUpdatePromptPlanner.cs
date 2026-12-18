using System;

namespace FireAxe;

// Candidate selection for the workshop update summary prompt (upstream
// issue #52). Pure functions over the nodes' current problem/ignore state;
// the GUI decides when to ask (first check after opening a directory and
// manual check-all) and what to do with the reply.
public static class WorkshopUpdatePromptPlanner
{
    // Items worth offering in the prompt, sorted by name: valid, carrying
    // an update-available problem, not already downloading/checking, and
    // not ignored for exactly the available version. A missing file
    // (download-required) is not an update and never enters the prompt.
    public static IReadOnlyList<WorkshopVpkAddon> GetPromptCandidates(IEnumerable<WorkshopVpkAddon> addons)
    {
        ArgumentNullException.ThrowIfNull(addons);

        return addons
            .Where(IsPromptCandidate)
            .OrderBy(addon => addon.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(addon => addon.PublishedFileId)
            .ToArray();
    }

    public static bool IsPromptCandidate(WorkshopVpkAddon addon)
    {
        ArgumentNullException.ThrowIfNull(addon);

        return IsPromptCandidate(
            addon.IsValid,
            addon.AvailableUpdateTimeUpdated ?? GetUpdateAvailableProblem(addon)?.TimeUpdated,
            addon.Problems.Any(problem => problem is AddonDownloadRequiredProblem),
            addon.DownloadItem is not null || addon.DownloadCheckTask is { IsCompleted: false },
            addon.IgnoredUpdateTimeUpdated);
    }

    internal static bool IsPromptCandidate(
        bool isValid,
        ulong? updateTimeUpdated,
        bool hasDownloadRequiredProblem,
        bool isDownloadingOrChecking,
        ulong? ignoredUpdateTimeUpdated)
    {
        return isValid
            && updateTimeUpdated.HasValue
            && !hasDownloadRequiredProblem
            && !isDownloadingOrChecking
            && ignoredUpdateTimeUpdated != updateTimeUpdated;
    }

    public static AddonUpdateAvailableProblem? GetUpdateAvailableProblem(WorkshopVpkAddon addon)
    {
        ArgumentNullException.ThrowIfNull(addon);

        return addon.Problems.OfType<AddonUpdateAvailableProblem>().FirstOrDefault();
    }

    // Items with an ignored-update record, for the ignored-updates tool,
    // sorted by status priority (newer version first) then by name.
    // Disabled groups are included; reference nodes are not workshop
    // addons and never appear.
    public static IReadOnlyList<WorkshopVpkAddon> GetIgnoredUpdates(IEnumerable<WorkshopVpkAddon> addons)
    {
        ArgumentNullException.ThrowIfNull(addons);

        return addons
            .Where(addon => addon.IsValid && addon.IgnoredUpdateTimeUpdated.HasValue)
            .OrderBy(addon => GetStatusPriority(ClassifyIgnoredUpdate(addon)))
            .ThenBy(addon => addon.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(addon => addon.PublishedFileId)
            .ToArray();
    }

    public static IgnoredWorkshopUpdateStatus ClassifyIgnoredUpdate(WorkshopVpkAddon addon)
    {
        ArgumentNullException.ThrowIfNull(addon);

        return ClassifyIgnoredUpdate(
            addon.DownloadItem is not null || addon.DownloadCheckTask is { IsCompleted: false },
            addon.AvailableUpdateTimeUpdated ?? GetUpdateAvailableProblem(addon)?.TimeUpdated,
            addon.IgnoredUpdateTimeUpdated,
            addon.Problems.Any(problem => problem is AddonDownloadRequiredProblem
                or AddonDownloadFailedProblem
                or AddonDetailsUnavailableProblem
                or InvalidPublishedFileIdProblem
                or AddonIsCollectionProblem));
    }

    internal static IgnoredWorkshopUpdateStatus ClassifyIgnoredUpdate(
        bool isDownloadingOrChecking,
        ulong? updateTimeUpdated,
        ulong? ignoredUpdateTimeUpdated,
        bool hasUnknownProblem)
    {
        if (isDownloadingOrChecking)
        {
            return IgnoredWorkshopUpdateStatus.InProgress;
        }
        if (updateTimeUpdated.HasValue)
        {
            return updateTimeUpdated == ignoredUpdateTimeUpdated
                ? IgnoredWorkshopUpdateStatus.IgnoredVersionPending
                : IgnoredWorkshopUpdateStatus.NewerVersionAvailable;
        }
        if (hasUnknownProblem)
        {
            return IgnoredWorkshopUpdateStatus.Unknown;
        }
        // No update mark: either up to date or not checked yet; the two
        // cannot be told apart from the marks alone.
        return IgnoredWorkshopUpdateStatus.NoUpdateMarker;
    }

    internal static int GetStatusPriority(IgnoredWorkshopUpdateStatus status) => status switch
    {
        IgnoredWorkshopUpdateStatus.NewerVersionAvailable => 0,
        IgnoredWorkshopUpdateStatus.IgnoredVersionPending => 1,
        IgnoredWorkshopUpdateStatus.InProgress => 2,
        IgnoredWorkshopUpdateStatus.Unknown => 3,
        _ => 4,
    };
}

// Status of an item in the ignored-updates tool, derived from its current
// problem marks (the tool never triggers a network check itself).
public enum IgnoredWorkshopUpdateStatus
{
    // An update newer than the ignored version is available.
    NewerVersionAvailable,
    // The ignored version is still the available update.
    IgnoredVersionPending,
    // Downloading or checking right now.
    InProgress,
    // Download required/failed, details unavailable, invalid id or a
    // collection: the update state cannot be determined.
    Unknown,
    // No update mark (up to date, or not checked yet).
    NoUpdateMarker,
}
