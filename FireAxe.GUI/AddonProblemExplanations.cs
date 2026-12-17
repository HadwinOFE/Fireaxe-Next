using System;
using FireAxe.Resources;

namespace FireAxe;

internal static class AddonProblemExplanations
{
    public static void Register(ObjectExplanationManager manager)
    {
        manager.Register<AddonFileMissingProblem>((problem, arg) =>
        {
            switch (problem.FileTypeMismatch)
            {
                case AddonFileTypeMismatch.ShouldBeDirectory:
                    return Texts.AddonFileNotExistProblemExplain_ShouldBeDirectory.FormatNoThrow(problem.FilePath);
                case AddonFileTypeMismatch.ShouldBeFile:
                    return Texts.AddonFileNotExistProblemExplain_ShouldBeFile.FormatNoThrow(problem.FilePath);
            }
            return Texts.AddonFileNotExistProblemExplain.FormatNoThrow(problem.FilePath);
        });
        manager.Register<AddonChildrenProblem>((problem, arg) => Texts.AddonChildProblemExplain);
        manager.Register<InvalidPublishedFileIdProblem>((problem, arg) => Texts.InvalidPublishedFileIdProblemExplain.FormatNoThrow(problem.PublishedFileId));
        manager.Register<WorkshopVpkNotLoadedProblem>((problem, arg) => Texts.WorkshopVpkFileNotLoadProblemExplain);
        manager.Register<AddonGroupEnableStrategyProblem>((problem, arg) => Texts.AddonGroupEnableStrategyProblemExplain);
        manager.Register<VpkAddonConflictProblem>((problem, arg) => Texts.VpkAddonConflictProblemExplain);
        manager.Register<AddonDependencyProblem>((problem, arg) => Texts.AddonDependenciesProblemExplain);
        manager.Register<AddonCircularRefProblem>((problem, arg) => Texts.AddonCircularRefProblemExplain);
        manager.Register<AddonDownloadFailedProblem>((problem, arg) => problem.Exception is NetworkFailure error
            ? ViewModels.ProxyDraft.Explain(error.Reason)
            : Texts.AddonDownloadFailedProblemExplain.FormatNoThrow(problem.Exception?.GetType().Name ?? "null",
                problem.FilePath, Uri.TryCreate(problem.Url, UriKind.Absolute, out var uri) ? uri.Host : ""));
        manager.Register<AddonDownloadRequiredProblem>((problem, arg) => Texts.AddonDownloadRequiredProblemExplain);
        manager.Register<AddonUpdateAvailableProblem>((problem, arg) => Texts.AddonUpdateAvailableProblemExplain);
        manager.Register<AddonDetailsUnavailableProblem>((problem, arg) => Texts.AddonDetailsUnavailableProblemExplain);
        manager.Register<AddonIsCollectionProblem>((problem, arg) => Texts.AddonIsCollectionProblemExplain);
        manager.Register<AddonInvalidRefSourceProblem>((problem, arg) => Texts.AddonInvalidRefSourceProblemExplain);
        manager.Register<InvalidVpkFileProblem>((problem, arg) => Texts.InvalidVpkFileProblemExplain);
    }
}
