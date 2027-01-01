// Production participant snapshots, verdicts and selectable diff pairs.
using System;
using FireAxe.Resources;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;

namespace FireAxe.AwAUIApp.Services;

internal sealed class ConflictFile(string file, AddonRoot root, VpkAddon[] participants,
    VpkAddonConflictResult result, Action changed) : IDisposable
{
    public VpkAddon[] Participants => participants;
    private CancellationTokenSource? _pending;
    private bool _disposed;

    public sealed record ComparisonDetail(string Name, string Badge);
    public ComparisonDetail[] Details { get; private set; } = [];
    public string? Verdict { get; private set; }
    public bool MetadataOnly { get; private set; }
    public bool Busy { get; private set; }

    private ConflictParticipant[] Snapshot()
    {
        return participants.Where(a => a.IsValid).DistinctBy(a => a.Id)
            .Select(a => new ConflictParticipant(a.Id, a.Name, a.IsEnabledInHierarchy,
                result.GetEffectivePriority(a), a.VpkFilePath)).ToArray();
    }

    public ConflictContentComparisonStatus? Status { get; private set; }
    public bool IsIdentical => Status == ConflictContentComparisonStatus.Identical;
    public bool IsDifferent => Status == ConflictContentComparisonStatus.Different;
    public bool Visible { get; internal set; } = true;

    public bool FromCache { get; private set; }

    internal async Task CheckAsync(VpkConflictBatch batch, bool cacheOnly, CancellationToken token)
    {
        if (_disposed || !root.IsValid) return;
        _pending?.Cancel();
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(token);
        _pending = pending;
        Busy = !cacheOnly;
        try
        {
            if (Busy) changed();
            pending.Token.ThrowIfCancellationRequested();
            var snapshot = Snapshot();
            var comparison = await batch.CheckAsync(File, snapshot, cacheOnly, pending.Token);
            if (pending.IsCancellationRequested || !root.IsValid || !snapshot.SequenceEqual(Snapshot())) return;
            FromCache = cacheOnly && comparison != null;
            Status = comparison?.Status;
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
    private int _leftIndex, _rightIndex = 1;
    private bool _pairChosen;
    public string[] DiffNames { get; private set; } = [];
    public bool ShowSelectors => DiffNames.Length >= 3;
    public int LeftIndex
    {
        get => _leftIndex;
        set => SelectSide(ref _leftIndex, value);
    }
    public int RightIndex
    {
        get => _rightIndex;
        set => SelectSide(ref _rightIndex, value);
    }

    private void SelectSide(ref int index, int value)
    {
        if (!Expanded || _disposed || index == value || (uint)value >= DiffNames.Length) return;
        _pairChosen = true;
        index = value;
        _ = LoadDiffAsync();
    }

    public ConflictTextResult? Diff { get; private set; }
    public string? DiffMessage { get; private set; }
    public bool Expanded
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            _diff?.Cancel();
            Diff = null;
            DiffMessage = null;
            if (value && !_disposed && VpkConflictTextDiff.Supports(File))
            {
                DiffNames = Snapshot().Select(p => p.Name).ToArray();
                _ = LoadDiffAsync();
            }
        }
    }

    private async Task LoadDiffAsync()
    {
        _diff?.Cancel();
        Diff = null;
        using var pending = new CancellationTokenSource();
        _diff = pending;
        DiffMessage = Texts.ConflictCompareComparing;
        try
        {
            var snapshot = Snapshot();
            var result = await VpkConflictTextDiff.LoadAsync(File, snapshot, pending.Token, LeftIndex,
                _pairChosen ? RightIndex : null);
            if (pending.IsCancellationRequested || !root.IsValid || !snapshot.SequenceEqual(Snapshot())) return;
            _pairChosen = true;
            _rightIndex = result.RightIndex;
            DiffMessage = result.Error switch
            {
                ConflictTextDiffError.FileTooLarge => Texts.ConflictDiffTooLarge,
                ConflictTextDiffError.TooManyLines => Texts.ConflictDiffTooManyLines,
                ConflictTextDiffError.UnsupportedEncoding => Texts.ConflictDiffUnsupportedEncoding,
                ConflictTextDiffError.ReadFailed => Texts.ConflictDiffReadFailed,
                _ => null
            };
            Diff = result.Diff;
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        finally
        {
            if (_diff == pending)
            {
                _diff = null;
                if (!_disposed) changed();
            }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _diff?.Cancel();
        _pending?.Cancel();
    }

    public string File => file;
}
