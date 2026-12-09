using System;

namespace FireAxe;

public class AddonUpdateAvailableProblem : AddonProblem
{
    public AddonUpdateAvailableProblem(AddonNode addon, ulong timeUpdated) : base(addon)
    {
        TimeUpdated = timeUpdated;
    }

    // The workshop version (PublishedFileDetails.TimeUpdated) that is
    // available but not downloaded yet. The update summary prompt and the
    // ignored-updates tool compare it against
    // WorkshopVpkAddon.IgnoredUpdateTimeUpdated to tell "the version the
    // user ignored" apart from "a newer version appeared since".
    public ulong TimeUpdated { get; }
}
