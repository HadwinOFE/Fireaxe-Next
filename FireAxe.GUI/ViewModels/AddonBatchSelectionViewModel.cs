using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Reactive.Concurrency;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Threading;
using FireAxe.Resources;
using ReactiveUI;

namespace FireAxe.ViewModels;

public sealed class AddonBatchSelectionViewModel : ViewModelBase, IDisposable
{
    public sealed record TagCoverage(string Name, bool Shared, Action Execute)
    {
        public void Toggle() => Execute();
        public string ActionLabel => Shared ? Texts.BatchPanelRemove : Texts.BatchPanelComplete;
    }

    private readonly Subject<bool> _changes = new();
    private readonly IDisposable _subscription;
    private AddonNode[] _observed = [];

    public AddonBatchSelectionViewModel(AddonNodeExplorerViewModel explorer)
    {
        Explorer = explorer;
        _subscription = _changes.Throttle(TimeSpan.FromMilliseconds(80),
            new SynchronizationContextScheduler(SynchronizationContext.Current!)).Subscribe(_ => Refresh());
        Explorer.SelectedNodes.CollectionChanged += SelectionChanged;
    }

    public AddonNodeExplorerViewModel Explorer { get; }
    public int WorkshopCount { get; private set; }
    public int LocalCount { get; private set; }
    public int GroupCount { get; private set; }
    public int ReferenceCount { get; private set; }
    public int EnabledCount { get; private set; }
    public long KnownBytes { get; private set; }
    public bool HasGroups => GroupCount > 0;
    public bool CanIgnoreConflictCheck => _observed.Any(n => n is VpkAddon { IsConflictCheckIgnored: false });
    public bool CanRestoreConflictCheck => _observed.Any(n => n is VpkAddon { IsConflictCheckIgnored: true });
    public bool HasVpkAddons => CanIgnoreConflictCheck || CanRestoreConflictCheck;
    public string Title => string.Format(Texts.BatchPanelTitle, _observed.Length);
    public string Composition => string.Format(Texts.BatchPanelComposition, WorkshopCount, LocalCount, GroupCount, ReferenceCount);
    public string Summary => string.Format(Texts.BatchPanelSummary, EnabledCount, _observed.Length - EnabledCount,
        Utils.GetReadableBytes(KnownBytes));
    public string Preview => string.Join(", ", _observed.Take(8).Select(n => n.Name)) + (_observed.Length > 8 ? "…" : "");
    public IReadOnlyList<TagCoverage> Tags { get; private set; } = [];
    public string? PriorityText { get; set => this.RaiseAndSetIfChanged(ref field, value); }
    public string? TagText { get; set => this.RaiseAndSetIfChanged(ref field, value); }

    private void SelectionChanged(object? sender, NotifyCollectionChangedEventArgs args) => _changes.OnNext(true);

    private void NodeChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(AddonNode.IsEnabled) or nameof(AddonNode.FileSize)
            or nameof(VpkAddon.IsConflictCheckIgnored)
            or nameof(AddonNode.Name) or nameof(AddonNode.TagsInHierarchy) or nameof(AddonNode.IsPendingDeletion))
            _changes.OnNext(true);
    }

    // Commands always use the live selection, even during the debounce interval.
    private AddonNode[] Selection() => Explorer.SelectedNodes
        .Where(n => n.IsValid && !n.IsPendingDeletion && n.Root == Explorer.AddonRoot).ToArray();

    public void Refresh()
    {
        foreach (var node in _observed) node.PropertyChanged -= NodeChanged;
        _observed = Selection();
        foreach (var node in _observed) node.PropertyChanged += NodeChanged;
        WorkshopCount = _observed.Count(n => n is WorkshopVpkAddon);
        GroupCount = _observed.Count(n => n is AddonGroup);
        ReferenceCount = _observed.Count(n => n is RefAddonNode);
        LocalCount = _observed.Length - WorkshopCount - GroupCount - ReferenceCount;
        EnabledCount = _observed.Count(n => n.IsEnabled);
        KnownBytes = _observed.Sum(n => n.FileSize ?? 0);
        Tags = _observed.SelectMany(n => n.Tags).GroupBy(tag => tag)
            .Select(group =>
            {
                bool shared = group.Count() == _observed.Length;
                return new TagCoverage(group.Key, shared, () => SetTag(group.Key, !shared));
            }).ToArray();
        this.RaisePropertyChanged(string.Empty);
    }

    public void IgnoreConflictCheck() => SetConflictCheckIgnored(true);
    public void RestoreConflictCheck() => SetConflictCheckIgnored(false);

    private void SetConflictCheckIgnored(bool ignored)
    {
        foreach (var addon in Selection().OfType<VpkAddon>())
            if (addon.IsConflictCheckIgnored != ignored)
                addon.IsConflictCheckIgnored = ignored;
    }

    public void ApplyPriority()
    {
        if (!int.TryParse(PriorityText, out int priority)) return;
        foreach (var node in Selection()) node.Priority = priority;
    }

    public void Increase() => Step(1);
    public void Decrease() => Step(-1);

    private void Step(int delta)
    {
        foreach (var node in Selection())
            node.Priority = (int)Math.Clamp((long)node.Priority + delta, int.MinValue, int.MaxValue);
    }

    public void AddTag()
    {
        if (TagText?.Trim() is not { Length: > 0 } tag) return;
        SetTag(tag, true);
        TagText = null;
    }

    private void SetTag(string tag, bool add)
    {
        var nodes = Selection();
        if (nodes.Length == 0) return;
        if (add) Explorer.AddonRoot.AddCustomTag(tag);
        foreach (var node in nodes)
        {
            if (add) node.AddTag(tag);
            else node.RemoveTag(tag);
        }
        Refresh();
        if (Explorer.IsFilterEnabled) Explorer.Refresh();
    }

    public void Dispose()
    {
        Explorer.SelectedNodes.CollectionChanged -= SelectionChanged;
        foreach (var node in _observed) node.PropertyChanged -= NodeChanged;
        _subscription.Dispose();
        _changes.Dispose();
    }
}
