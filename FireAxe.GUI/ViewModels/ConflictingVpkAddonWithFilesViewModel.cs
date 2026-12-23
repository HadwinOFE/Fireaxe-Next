using System;
using ReactiveUI;
using FireAxe.Resources;
using System.Collections.Generic;

namespace FireAxe.ViewModels;

public class ConflictingVpkAddonWithFilesViewModel : ViewModelBase
{
    public ConflictingVpkAddonWithFilesViewModel(AddonRoot addonRoot, Guid addonId, IEnumerable<string> files, VpkAddonConflictResult? result = null)
    {
        ArgumentNullException.ThrowIfNull(addonRoot);
        ArgumentNullException.ThrowIfNull(files);

        AddonViewModel = new AddonNodeSimpleViewModel(addonRoot, addonId);
        Files = files;
        Actions = ConflictActions.Create(AddonViewModel, result);
    }

    public AddonNodeSimpleViewModel AddonViewModel { get; }

    public ConflictActions? Actions { get; }

    public ConflictingVpkFileWithAddonsViewModel.ConflictAddonEntryRow Card => field ??= new(AddonViewModel, Actions);

    public IEnumerable<string> Files { get; }
}
public sealed class ConflictActions(VpkAddon addon, VpkAddonConflictResult result)
{
    public static ConflictActions? Create(AddonNodeSimpleViewModel vm, VpkAddonConflictResult? result) =>
        result != null && vm.Addon is VpkAddon addon ? new(addon, result) : null;

    public string Priority { get; } = Texts.ConflictIgnorePriority.FormatNoThrow(result.GetEffectivePriority(addon));

    public void Prefer() => Apply(() => result.TryPrioritize(addon));
    public void Disable() => Apply(() => result.TryDisable(addon));
    public void Ignore() => Apply(() => addon.IsConflictCheckIgnored = true);

    private void Apply(Action change)
    {
        if (!addon.IsValid) return;
        change();
        MessageBus.Current.SendMessage(new ConflictChange(addon.Root));
    }
}
