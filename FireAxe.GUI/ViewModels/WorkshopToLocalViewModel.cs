using FireAxe.Resources;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Status = FireAxe.WorkshopVpkAddon.ConvertToLocalStatus;

namespace FireAxe.ViewModels;

public sealed class WorkshopToLocalViewModel : ViewModelBase
{
    public sealed class WorkshopToLocalRow(WorkshopVpkAddon addon)
    {
        public WorkshopVpkAddon Addon { get; } = addon;
        public string Name { get; } = addon.Name;
        public string MetadataText { get; } = $"{addon.Group?.NodePath ?? Texts.RootGroup} · ID {addon.PublishedFileId}";
        public Status State { get; } = addon.InspectConvertToLocal();
        public bool Ready => State == Status.Succeeded;
        public bool Unavailable { get; } = FailedCheck(addon);
        public bool Warning => Ready && Unavailable;
        public bool Success => Ready && !Unavailable;
        public string StatusText => State switch
        {
            Status.Succeeded => Warning ? Texts.LocalUnavailable : Texts.LocalReady,
            Status.Busy => Texts.LocalBusy,
            Status.VpkFileMissing => Texts.LocalMissing,
            Status.AmbiguousVpkFile => Texts.LocalAmbiguous,
            Status.TargetFileExists => Texts.LocalConflict,
            _ => Texts.LocalBlocked
        };
        private CompactAddonPreviewViewModel? _preview;
        public CompactAddonPreviewViewModel Preview => _preview ??= new(Addon);
        public void Locate()
        {
            if (Addon.IsValid) MessageBus.Current.SendMessage(new AddonNodeJumpMessage(Addon));
        }
    }

    private readonly AddonRoot _root;
    internal AddonRoot Root => _root;
    internal bool RootIsValid => _root.IsValid;
    private WorkshopToLocalRow[] _all = [];
    private int _readyCount;
    public WorkshopToLocalViewModel(AddonRoot root)
    {
        _root = root;
        SelectedRows.CollectionChanged += (_, _) => UpdateSelection();
        Refresh();
    }

    public string[] Filters { get; } = [Texts.LocalAll, Texts.LocalReady, Texts.LocalUnavailable, Texts.LocalBlocked];
    public ObservableCollection<WorkshopToLocalRow> SelectedRows { get; } = [];
    public WorkshopToLocalRow[] Rows { get; private set => this.RaiseAndSetIfChanged(ref field, value); } = [];
    public string Search
    {
        get;
        set { this.RaiseAndSetIfChanged(ref field, value ?? ""); Filter(); }
    } = "";
    public int FilterIndex
    {
        get;
        set { this.RaiseAndSetIfChanged(ref field, value); Filter(); }
    }
    public string Summary => Texts.LocalSummary.FormatNoThrow(_all.Length, _readyCount, SelectedRows.Count);
    public bool CanConvert => SelectedRows.Any(row => row.Ready);
    public bool HasOne => SelectedRows.Count == 1;
    public bool CanOpen => HasOne && SelectedRows[0].Addon.PublishedFileId != null;
    public bool HasSelection => SelectedRows.Count > 0;
    public string EmptyMessage => _all.Length == 0 ? Texts.LocalStart : Texts.LocalEmpty;
    public bool IsEmpty => Rows.Length == 0;
    public bool IsBusy { get; private set => this.RaiseAndSetIfChanged(ref field, value); }
    public double Progress { get; private set => this.RaiseAndSetIfChanged(ref field, value); }
    public string ProgressText { get; private set => this.RaiseAndSetIfChanged(ref field, value); } = "";
    public string? Result { get; private set => this.RaiseAndSetIfChanged(ref field, value); }

    private void UpdateSelection()
    {
        this.RaisePropertyChanged(nameof(Summary));
        this.RaisePropertyChanged(nameof(CanConvert));
        this.RaisePropertyChanged(nameof(HasSelection));
        this.RaisePropertyChanged(nameof(HasOne));
        this.RaisePropertyChanged(nameof(CanOpen));
    }

    private static bool FailedCheck(WorkshopVpkAddon addon) =>
        addon.Problems.Any(p => p is InvalidPublishedFileIdProblem or AddonDetailsUnavailableProblem);

    private bool Eligible(AddonNode node) => node.IsValid && node.Root == _root && !node.IsPendingDeletion;

    public void AddNodes(IEnumerable<AddonNode> nodes) =>
        Preselect(nodes.Where(Eligible).SelectMany(n => n.GetSelfAndDescendantsByDfsPreorder()).OfType<WorkshopVpkAddon>());

    public void AddFailed()
    {
        if (!RootIsValid || IsBusy) return;
        var failed = _root.GetDescendants().OfType<WorkshopVpkAddon>().Where(a => Eligible(a) && FailedCheck(a)).ToArray();
        if (failed.Length == 0) Result = Texts.LocalNoneFailed;
        else Preselect(failed);
    }

    public void RemoveSelected()
    {
        if (!RootIsValid || IsBusy) return;
        var selected = SelectedRows.ToHashSet();
        Rebuild(_all.Where(row => !selected.Contains(row)).Select(row => row.Addon));
    }

    public void ClearList()
    {
        if (IsBusy) return;
        Rebuild([]);
        Search = "";
        FilterIndex = 0;
    }

    public void Refresh()
    {
        if (!RootIsValid || IsBusy) return;
        Rebuild(_all.Select(row => row.Addon));
    }

    private void Rebuild(IEnumerable<WorkshopVpkAddon> addons)
    {
        Result = null;
        _all = addons.Where(Eligible).Distinct().Select(a => new WorkshopToLocalRow(a)).ToArray();
        this.RaisePropertyChanged(nameof(EmptyMessage));
        _readyCount = _all.Count(r => r.Ready);
        Filter();
    }

    private void Filter()
    {
        var selected = SelectedRows.Select(r => r.Addon).ToHashSet();
        SelectedRows.Clear();
        Rows = _all.Where(row => (FilterIndex switch
        {
            1 => row.Ready, 2 => row.Warning, 3 => !row.Ready, _ => true
        }) && (row.Name.Contains(Search, StringComparison.OrdinalIgnoreCase)
            || row.MetadataText.Contains(Search, StringComparison.OrdinalIgnoreCase))).ToArray();
        foreach (var row in Rows.Where(row => selected.Contains(row.Addon))) SelectedRows.Add(row);
        this.RaisePropertyChanged(nameof(IsEmpty));
        UpdateSelection();
    }

    public void Preselect(IEnumerable<WorkshopVpkAddon> addons)
    {
        if (!RootIsValid || IsBusy) return;
        var selected = addons.Where(Eligible).ToHashSet();
        SelectedRows.Clear();
        if (Search.Length > 0) Search = "";
        if (FilterIndex != 0) FilterIndex = 0;
        Rebuild(_all.Select(row => row.Addon).Concat(selected));
        foreach (var row in Rows.Where(r => selected.Contains(r.Addon))) SelectedRows.Add(row);
    }

    public void SelectReady()
    {
        SelectedRows.Clear();
        foreach (var row in Rows.Where(row => row.Ready)) SelectedRows.Add(row);
    }

    public void Locate() { if (HasOne) SelectedRows[0].Locate(); }
    public void OpenPage()
    {
        if (CanOpen && SelectedRows[0].Addon.PublishedFileId is { } id) Utils.OpenWorkshopPage(id);
    }

    public async Task ConvertAsync(Func<string, Task<bool>> confirm)
    {
        if (IsBusy || !CanConvert || !_root.IsValid) return;
        var selection = SelectedRows.ToArray();
        if (!await confirm(Texts.ConvertToLocalBatchConfirmMessage.FormatNoThrow(selection.Count(r => r.Ready)))
            || !_root.IsValid || IsBusy) return;
        IsBusy = true;
        Result = null;
        Progress = 0;
        int converted = 0, skipped = 0, failed = 0;
        try
        {
            using (_root.BeginBatchMutation())
            {
                for (int i = 0; i < selection.Length && _root.IsValid; i++)
                {
                    var row = selection[i];
                    ProgressText = Texts.LocalProgress.FormatNoThrow(i + 1, selection.Length);
                    if (!row.Ready || !row.Addon.IsValid || row.Addon.IsPendingDeletion) skipped++;
                    else
                    {
                        var result = await row.Addon.ConvertToLocalAsync();
                        if (result.IsSucceeded) converted++;
                        else if (result.Status == Status.Failed) failed++;
                        else skipped++;
                    }
                    Progress = (i + 1d) / selection.Length;
                }
            }
            if (!_root.IsValid) return;
            _root.Check();
        }
        finally
        {
            IsBusy = false;
            Refresh();
        }
        Result = Texts.LocalResult.FormatNoThrow(converted, skipped, failed);
    }
}
