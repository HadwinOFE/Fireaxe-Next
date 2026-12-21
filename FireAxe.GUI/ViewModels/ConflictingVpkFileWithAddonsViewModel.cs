using System;
using ReactiveUI;
using System.Collections.Generic;
using System.Linq;

namespace FireAxe.ViewModels;

public class ConflictingVpkFileWithAddonsViewModel : ViewModelBase
{
    public ConflictingVpkFileWithAddonsViewModel(string file, AddonRoot addonRoot, IEnumerable<Guid> addonIds, VpkAddonConflictResult? result = null)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(addonRoot);
        ArgumentNullException.ThrowIfNull(addonIds);

        Root = addonRoot;
        File = file;
        AddonViewModels = addonIds.Select(id => new AddonNodeSimpleViewModel(addonRoot, id)).ToArray();
        Rows = AddonViewModels.Select(vm => new ConflictAddonEntryRow(vm, ConflictActions.Create(vm, result))).ToArray();
    }

    public sealed record ConflictAddonEntryRow(AddonNodeSimpleViewModel Mod, ConflictActions? Actions);
    public ConflictAddonEntryRow[] Rows { get; }
    private AddonRoot Root { get; }
    public void IgnoreGlobal() => MessageBus.Current.SendMessage(new ConflictChange(Root, File));

    public string File { get; }

    public IEnumerable<AddonNodeSimpleViewModel> AddonViewModels { get; }
}