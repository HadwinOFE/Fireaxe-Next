using Avalonia.Threading;
using FireAxe.Resources;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace FireAxe.ViewModels;

public enum DeploymentDecision { Cancel, Push, DisableAndPush }
public abstract class DeploymentRow : ViewModelBase
{
    public abstract bool Expanded { get; set; }
}

public sealed class DeploymentGroupHeaderRow : DeploymentRow
{
    private readonly DeploymentViewModel _owner;
    internal DeploymentEntryRow[] Entries { get; }
    public string Title { get; }

    internal DeploymentGroupHeaderRow(DeploymentViewModel owner, string title, DeploymentEntryRow[] entries, bool expanded)
    {
        _owner = owner;
        Entries = entries;
        Title = $"{title} ({entries.Length})";
        _expanded = expanded;
    }

    private bool _expanded;
    public override bool Expanded
    {
        get => _expanded;
        set
        {
            if (_expanded == value) return;
            this.RaiseAndSetIfChanged(ref _expanded, value);
            _owner.GroupChanged(this);
        }
    }
}

public sealed class DeploymentEntryRow : DeploymentRow, IDisposable
{
    private readonly DeploymentViewModel _owner;
    public VpkAddon? Addon { get; }
    public DeploymentItem? Item { get; }
    public string Title { get; }
    public string? Target { get; }
    public string? LinkPath => Item?.LinkPath;
    public string Order { get; }
    public string Badge { get; }
    public bool CanLocate => Addon is { IsValid: true, IsPendingDeletion: false };
    public string LocateHint => CanLocate ? Texts.ToolLocateThumbnailHint : Texts.DeploymentCannotLocate;
    public AddonNodeSimpleViewModel? Preview => CanLocate ? field ??= new CompactAddonPreviewViewModel(Addon!) : null;
    public bool CanRevealLink => File.Exists(LinkPath);
    public bool CanRevealTarget => File.Exists(Target) || Directory.Exists(Target);
    public bool CanCopy => Target != null;

    internal DeploymentEntryRow(DeploymentViewModel owner, string title, string? target, DeploymentItem? item = null,
        VpkAddon? addon = null)
    {
        _owner = owner;
        Item = item;
        Title = title;
        Target = target;
        Addon = addon;
        if (addon != null) addon.PropertyChanged += OnAddonChanged;
        Order = item == null ? "" : $"{item.OldIndex?.ToString() ?? "–"} → {item.NewIndex?.ToString() ?? "–"}";
        var flags = item?.Flags ?? DeploymentItemFlags.None;
        Badge = flags.HasFlag(DeploymentItemFlags.BrokenSymlink) ? Texts.DeploymentBroken :
            flags.HasFlag(DeploymentItemFlags.Duplicate) ? Texts.DeploymentDuplicate :
            flags.HasFlag(DeploymentItemFlags.WillEnable) ? Texts.DeploymentEnable :
            flags.HasFlag(DeploymentItemFlags.OrderChanged) ? Texts.DeploymentOrderChanged :
            flags.HasFlag(DeploymentItemFlags.InvalidValue) ? Texts.DeploymentInvalid :
            flags.HasFlag(DeploymentItemFlags.LinkWithoutEntry) ? Texts.DeploymentMissingEntry : "";
    }

    private void OnAddonChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(AddonNode.IsValid) or nameof(AddonNode.IsPendingDeletion))) return;
        this.RaisePropertyChanged(nameof(CanLocate));
        this.RaisePropertyChanged(nameof(LocateHint));
        this.RaisePropertyChanged(nameof(Preview));
    }

    public void Jump()
    {
        if (CanLocate) MessageBus.Current.SendMessage(new AddonNodeJumpMessage(Addon!));
    }

    public void RevealLink()
    {
        if (CanRevealLink) Utils.ShowInFileExplorer(LinkPath!);
    }

    public void RevealTarget()
    {
        if (CanRevealTarget) Utils.ShowInFileExplorer(Target!);
    }

    private bool _expanded;
    public override bool Expanded
    {
        get => _expanded;
        set => _owner.SetEntryExpanded(this, value);
    }

    internal void ApplyExpanded(bool value)
    {
        this.RaiseAndSetIfChanged(ref _expanded, value, nameof(Expanded));
        if (!value) return;
        this.RaisePropertyChanged(nameof(CanRevealLink));
        this.RaisePropertyChanged(nameof(CanRevealTarget));
    }

    public void Dispose()
    {
        if (Addon != null) Addon.PropertyChanged -= OnAddonChanged;
    }
}

public sealed class DeploymentViewModel(AddonRoot root, bool confirm) : ViewModelBase, IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private bool _busy;
    private bool _stale;
    private DeploymentReport? _report;

    public bool Confirm => confirm;
    public bool Busy { get => _busy; private set => this.RaiseAndSetIfChanged(ref _busy, value); }
    public bool Stale { get => _stale; private set => this.RaiseAndSetIfChanged(ref _stale, value); }
    public DeploymentReport? Report { get => _report; private set => this.RaiseAndSetIfChanged(ref _report, value); }
    private DeploymentGroupHeaderRow[] _groups = [];
    private DeploymentEntryRow? _expanded;
    public DeploymentRow[] VisibleRows { get; private set => this.RaiseAndSetIfChanged(ref field, value); } = [];
    public string Warning { get; private set; } = "";

    public async Task RefreshAsync()
    {
        if (Busy || _lifetime.IsCancellationRequested) return;
        Busy = true;
        Stale = false;
        root.Pushed -= OnPushed;
        root.Pushed += OnPushed;
        try
        {
            var game = root.GamePath;
            var report = await root.InspectDeploymentAsync(_lifetime.Token);
            if (_lifetime.IsCancellationRequested) return;
            Stale |= report.Stale;
            Report = report;
            ClearGroups();
            _groups = GroupItems(report, game).ToArray();
            UpdateRows();
            var reason = report.AddonListStatus switch
            {
                AddonListReadStatus.Missing => Texts.DeploymentMissing,
                AddonListReadStatus.Blank => Texts.DeploymentBlank,
                AddonListReadStatus.Locked => Texts.DeploymentLocked,
                AddonListReadStatus.Corrupt => Texts.DeploymentCorrupt,
                _ => Texts.DeploymentUnreadable
            };
            Warning = report.Status switch
            {
                DeploymentStatus.Unavailable => Texts.DeploymentUnavailable,
                DeploymentStatus.Partial => $"{Texts.DeploymentPartial} ({reason})",
                _ when report.Items.IsEmpty && report.Diagnostics.IsEmpty => Texts.DeploymentEmpty,
                _ => ""
            };
            this.RaisePropertyChanged(nameof(Warning));
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        finally { Busy = false; }
    }

    internal void SetEntryExpanded(DeploymentEntryRow entry, bool value)
    {
        if (entry.Expanded == value) return;
        // Update directly so closing the previous row cannot re-enter the public setter.
        var previous = _expanded;
        _expanded = value ? entry : null;
        if (value) previous?.ApplyExpanded(false);
        entry.ApplyExpanded(value);
    }

    internal void GroupChanged(DeploymentGroupHeaderRow group)
    {
        if (!group.Expanded && _expanded != null && group.Entries.Contains(_expanded)) _expanded.Expanded = false;
        UpdateRows();
    }

    private void UpdateRows()
    {
        var rows = new List<DeploymentRow>();
        foreach (var group in _groups)
        {
            rows.Add(group);
            if (group.Expanded) rows.AddRange(group.Entries);
        }
        VisibleRows = rows.ToArray();
    }

    private void ClearGroups()
    {
        foreach (var entry in _groups.SelectMany(g => g.Entries)) entry.Dispose();
        _expanded = null;
        _groups = [];
    }

    private IEnumerable<DeploymentGroupHeaderRow> GroupItems(DeploymentReport report, string game)
    {
        DeploymentEntryRow Entry(DeploymentItem item)
        {
            var addon = item.AddonId is Guid id && root.TryGetNodeById(id, out var node) ? node as VpkAddon : null;
            return new(this, item.Name, item.Target, item, addon);
        }

        var links = report.Items.Where(i => i.LinkName != null).ToDictionary(i => i.LinkName!);
        foreach (var group in report.Items.GroupBy(i => i.Change).OrderBy(g => g.Key))
        {
            var title = group.Key switch
            {
                DeploymentChangeKind.ToAdd => Texts.DeploymentToAdd,
                DeploymentChangeKind.ToRemove => Texts.DeploymentToRemove,
                _ => Texts.DeploymentUnchanged
            };
            yield return new(this, title, group.Select(Entry).ToArray(), group.Key != DeploymentChangeKind.Unchanged
                || group.Any(i => i.Flags != DeploymentItemFlags.None));
        }
        foreach (var group in report.Diagnostics.GroupBy(d => d.Kind))
        {
            var title = group.Key switch
            {
                DeploymentDiagnosticKind.BrokenSymlink => Texts.DeploymentBroken,
                DeploymentDiagnosticKind.Duplicate => Texts.DeploymentDuplicate,
                DeploymentDiagnosticKind.LinkWithoutEntry => Texts.DeploymentMissingEntry,
                DeploymentDiagnosticKind.EntryWithoutLink => Texts.DeploymentMissingLink,
                DeploymentDiagnosticKind.InvalidValue => Texts.DeploymentInvalid,
                _ => null
            };
            if (title != null)
                yield return new(this, $"{title} · {Texts.DeploymentDiagnosticNote}",
                    group.Select(d => links.TryGetValue(d.Name, out var item)
                    ? Entry(item) : new DeploymentEntryRow(this, d.Name, null)).ToArray(), true);
        }
        if (!report.ManualFiles.IsEmpty)
            yield return new(this, Texts.DeploymentManual, report.ManualFiles.Select(n =>
                new DeploymentEntryRow(this, n, Path.Join(GamePathUtils.GetAddonsPath(game), n))).ToArray(), false);
    }

    private void OnPushed() => Dispatcher.UIThread.Post(() => Stale = true);

    public void Dispose()
    {
        ClearGroups();
        root.Pushed -= OnPushed;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
