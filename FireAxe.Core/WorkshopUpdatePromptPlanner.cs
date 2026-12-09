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
            GetUpdateAvailableProblem(addon)?.TimeUpdated,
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
}
