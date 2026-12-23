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

    public sealed record ConflictAddonEntryRow(AddonNodeSimpleViewModel Mod, ConflictActions? Actions)
    {
        public AddonNodeSimpleViewModel Preview => field ??= Mod.Addon is { } addon ? new CompactAddonPreviewViewModel(addon) : Mod;
        public string? Name => Mod.Addon?.Name;
        public bool IsModEnabled => Mod.Addon?.IsEnabledInHierarchy == true;
        public string StatusText => IsModEnabled ? Texts.ConflictModEnabled : Texts.ConflictModDisabled;
        public string? PathText => Mod.Addon?.Group?.NodePath ?? Mod.Addon?.NodePath;
        public void Jump()
        {
            if (Mod.Addon is { IsValid: true } addon) MessageBus.Current.SendMessage(new AddonNodeJumpMessage(addon));
        }
    }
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

    public ConflictContentComparisonStatus? Status { get; private set => this.RaiseAndSetIfChanged(ref field, value); }
    public bool IsIdentical => Status == ConflictContentComparisonStatus.Identical;
    public bool IsDifferent => Status == ConflictContentComparisonStatus.Different;
    public bool Visible { get; internal set => this.RaiseAndSetIfChanged(ref field, value); } = true;

    public Task CompareAsync() => CheckAsync(new VpkConflictBatch(), false, default);

    internal async Task CheckAsync(VpkConflictBatch batch, bool cacheOnly, CancellationToken token)
    {
        if (_disposed || !Root.IsValid) return;
        _pending?.Cancel();
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(token);
        _pending = pending;
        Busy = !cacheOnly;
        try
        {
            var snapshot = Snapshot();
            var comparison = await batch.CheckAsync(File, snapshot, cacheOnly, pending.Token);
            if (pending.IsCancellationRequested || !Root.IsValid || !snapshot.SequenceEqual(Snapshot())) return;
            Status = comparison?.Status;
            this.RaisePropertyChanged(nameof(IsIdentical));
            this.RaisePropertyChanged(nameof(IsDifferent));
            if (comparison == null)
            {
                Verdict = null;
                Details = [];
                MetadataOnly = false;
                return;
            }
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
            if (_pending == pending)
            {
                _pending = null;
                Busy = false;
            }
        }
    }

    private CancellationTokenSource? _diff;
    public ConflictTextResult? Diff { get; private set => this.RaiseAndSetIfChanged(ref field, value); }
    public string? DiffMessage { get; private set => this.RaiseAndSetIfChanged(ref field, value); }
    public bool Expanded
    {
        get;
        set
        {
            if (field == value) return;
            this.RaiseAndSetIfChanged(ref field, value);
            _diff?.Cancel();
            Diff = null;
            DiffMessage = null;
            if (value && !_disposed && VpkConflictTextDiff.Supports(File)) _ = LoadDiffAsync();
        }
    }

    private async Task LoadDiffAsync()
    {
        using var pending = new CancellationTokenSource();
        _diff = pending;
        DiffMessage = Texts.ConflictCompareComparing;
        try
        {
            var snapshot = Snapshot();
            var result = await VpkConflictTextDiff.LoadAsync(File, snapshot, pending.Token);
            if (pending.IsCancellationRequested || !Root.IsValid || !snapshot.SequenceEqual(Snapshot())) return;
            Diff = result;
            DiffMessage = result == null ? Texts.ConflictDiffUnavailable : null;
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        finally
        {
            if (_diff == pending) _diff = null;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _diff?.Cancel();
        _pending?.Cancel();
    }

    public string File { get; }

    public IEnumerable<AddonNodeSimpleViewModel> AddonViewModels { get; }
}