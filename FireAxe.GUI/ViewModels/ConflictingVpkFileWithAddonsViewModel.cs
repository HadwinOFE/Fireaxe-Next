using System;
using ReactiveUI;
using FireAxe.Resources;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;

namespace FireAxe.ViewModels;

public class ConflictingVpkFileWithAddonsViewModel : ViewModelBase, IDisposable
{
    public ConflictingVpkFileWithAddonsViewModel(string file, AddonRoot addonRoot, IEnumerable<Guid> addonIds, VpkAddonConflictResult? result = null, VpkAddon? current = null)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(addonRoot);
        ArgumentNullException.ThrowIfNull(addonIds);

        Root = addonRoot;
        _current = current;
        _result = result;
        File = file;
        AddonViewModels = addonIds.Select(id => new AddonNodeSimpleViewModel(addonRoot, id)).ToArray();
        Rows = AddonViewModels.Select(vm => new ConflictAddonEntryRow(vm, ConflictActions.Create(vm, result))).ToArray();
    }

    public sealed record ConflictAddonEntryRow(AddonNodeSimpleViewModel Mod, ConflictActions? Actions);
    public ConflictAddonEntryRow[] Rows { get; }
    private AddonRoot Root { get; }
    public void IgnoreGlobal() => MessageBus.Current.SendMessage(new ConflictChange(Root, File));

    private readonly VpkAddon? _current;
    private readonly VpkAddonConflictResult? _result;
    private CancellationTokenSource? _pending;
    private bool _disposed;

    public sealed record ComparisonDetail(string Name, string Badge);
    public ComparisonDetail[] Details { get; private set => this.RaiseAndSetIfChanged(ref field, value); } = [];
    public string? Verdict { get; private set => this.RaiseAndSetIfChanged(ref field, value); }
    public bool MetadataOnly { get; private set => this.RaiseAndSetIfChanged(ref field, value); }
    public bool Busy { get; private set => this.RaiseAndSetIfChanged(ref field, value); }

    private ConflictParticipant[] Snapshot()
    {
        var addons = AddonViewModels.Select(vm => vm.Addon).OfType<VpkAddon>();
        if (_current != null) addons = addons.Prepend(_current);
        return addons.Where(a => a.IsValid).DistinctBy(a => a.Id)
            .Select(a => new ConflictParticipant(a.Id, a.Name, a.IsEnabledInHierarchy,
                _result?.GetEffectivePriority(a) ?? a.PriorityInHierarchy, a.VpkFilePath)).ToArray();
    }

    public async Task CompareAsync()
    {
        if (_disposed || Busy || !Root.IsValid) return;
        using var pending = new CancellationTokenSource();
        _pending = pending;
        Busy = true;
        Verdict = null;
        Details = [];
        MetadataOnly = false;
        try
        {
            var snapshot = Snapshot();
            var comparison = await VpkConflictContentComparer.CompareAsync(File, snapshot, pending.Token);
            if (pending.IsCancellationRequested || !Root.IsValid || !snapshot.SequenceEqual(Snapshot())) return;
            MetadataOnly = comparison.Entries.Any(e => e.MetadataOnly);
            Details = comparison.Entries.Where(e => e.Error != null || snapshot.Length > 2)
                .Select(e => new ComparisonDetail(e.Participant.Name, e.Error switch
                {
                    ConflictReadError.MissingFile => Texts.ConflictCompareMissingFile,
                    ConflictReadError.MissingShard => Texts.ConflictCompareMissingShard,
                    ConflictReadError.MissingEntry => Texts.ConflictCompareMissingEntry,
                    ConflictReadError.Truncated => Texts.ConflictCompareTruncated,
                    ConflictReadError.Crc => Texts.ConflictCompareCrc,
                    ConflictReadError.Ambiguous => Texts.ConflictCompareAmbiguous,
                    ConflictReadError.DirectoryTooLarge => Texts.ConflictCompareDirectoryTooLarge,
                    ConflictReadError.Changed => Texts.ConflictCompareChanged,
                    ConflictReadError.ReadFailed => Texts.ConflictCompareReadFailed,
                    _ => Texts.ConflictCompareGroup.FormatNoThrow(e.Group) + (e.MetadataOnly ? " · " + Texts.ConflictCompareMetadata : "")
                })).ToArray();
            Verdict = comparison.Status switch
            {
                ConflictContentComparisonStatus.Identical => Texts.ConflictCompareIdentical,
                ConflictContentComparisonStatus.Different => Texts.ConflictCompareDifferent,
                _ => Texts.ConflictCompareUnreadable
            };
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        finally
        {
            _pending = null;
            Busy = false;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _pending?.Cancel();
    }

    public string File { get; }

    public IEnumerable<AddonNodeSimpleViewModel> AddonViewModels { get; }
}