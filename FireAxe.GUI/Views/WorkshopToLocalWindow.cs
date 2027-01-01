using Status = FireAxe.WorkshopVpkAddon.ConvertToLocalStatus;
using AwAUI;
using AwAUI.UI;
using AwAUI.Platform;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Services;
using FireAxe.Resources;
using FireAxe.ViewModels;
using C = AwAUI.Controls;
using Icons = FireAxe.AwAUIApp.Theme.FireAxeIcons;

namespace FireAxe.AwAUIApp.Views;

internal sealed partial class WorkshopToLocalWindow(LibraryTools tools) : LibraryToolWindow(tools)
{
    internal sealed class Row(WorkshopVpkAddon addon)
    {
        internal WorkshopVpkAddon Addon => addon;
        internal string Metadata => $"{addon.Group?.NodePath ?? Texts.RootGroup} · ID {addon.PublishedFileId}";
        internal Status State { get; } = addon.InspectConvertToLocal();
        internal bool Ready => State == Status.Succeeded;
        internal bool Warning => Ready && FailedCheck(addon);
        internal string Label => State switch
        {
            Status.Succeeded => Warning ? Texts.LocalUnavailable : Texts.LocalReady,
            Status.Busy => Texts.LocalBusy,
            Status.VpkFileMissing => Texts.LocalMissing,
            Status.AmbiguousVpkFile => Texts.LocalAmbiguous,
            Status.TargetFileExists => Texts.LocalConflict,
            _ => Texts.LocalBlocked
        };
    }
    private readonly HashSet<WorkshopVpkAddon> _selected = [];
    private Row[] _all = [];
    private ToolList<Row>? _list;
    private string _search = "";
    private int _filter;
    internal Row[] Rows { get; private set; } = [];
    internal bool Busy { get; private set; }
    internal string? Result { get; private set; }
    private bool Eligible(WorkshopVpkAddon addon) => addon.IsValid && addon.Root == Library && !addon.IsPendingDeletion;
    private static bool FailedCheck(WorkshopVpkAddon addon) =>
        addon.Problems.Any(p => p is InvalidPublishedFileIdProblem or AddonDetailsUnavailableProblem);

    internal void Preselect(IEnumerable<AddonNode> nodes)
    {
        if (!Live || Busy) return;
        var selected = nodes.SelectMany(n => n.GetSelfAndDescendantsByDfsPreorder()).OfType<WorkshopVpkAddon>()
            .Where(Eligible).Distinct().ToArray();
        _selected.Clear();
        _selected.UnionWith(selected);
        _search = "";
        _filter = 0;
        Rebuild(_all.Select(row => row.Addon).Concat(selected));
    }

    private void Rebuild(IEnumerable<WorkshopVpkAddon> addons)
    {
        Result = null;
        _all = addons.Where(Eligible).Distinct().Select(a => new Row(a)).ToArray();
        Filter(_search, _filter);
    }
    internal void Filter(string search, int index)
    {
        _search = search;
        _filter = index;
        Rows = _all.Where(r => (index switch { 1 => r.Ready, 2 => r.Warning, 3 => !r.Ready, _ => true })
            && (r.Addon.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                || r.Metadata.Contains(search, StringComparison.OrdinalIgnoreCase))).ToArray();
        _selected.IntersectWith(Rows.Select(r => r.Addon));
        Refresh();
    }

    private void AddFailed()
    {
        var failed = Library.GetDescendants().OfType<WorkshopVpkAddon>().Where(a => Eligible(a) && FailedCheck(a)).ToArray();
        if (failed.Length == 0) { Result = Texts.LocalNoneFailed; Refresh(); }
        else Preselect(failed);
    }

    internal async Task ConvertAsync(Func<string, Task<bool>> confirm)
    {
        var rows = Rows.Where(r => _selected.Contains(r.Addon)).ToArray();
        int count = rows.Count(r => r.Ready);
        if (!Live || Busy || count == 0 || !await confirm(Texts.ConvertToLocalBatchConfirmMessage.FormatNoThrow(count))
            || !Live || Busy) return;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Lifetime);
        var progress = new ProgressDialog(Tools, Texts.WorkshopToLocal, cancel.Cancel, Lifetime, HostWindow);
        Busy = true;
        Result = null;
        Refresh();
        int converted = 0, failed = 0;
        try
        {
            using (Library.BeginBatchMutation())
            {
                for (int i = 0; i < rows.Length && Live && !cancel.IsCancellationRequested; i++)
                {
                    progress.View?.Report(i, rows.Length, Texts.LocalProgress.FormatNoThrow(i + 1, rows.Length));
                    var row = rows[i];
                    if (!row.Ready || !Eligible(row.Addon)) continue;
                    var result = await row.Addon.ConvertToLocalAsync();
                    if (result.IsSucceeded) converted++;
                    else if (result.Status == Status.Failed) failed++;
                }
            }
            if (Live) { Library.Save(); Library.Check(); }
        }
        finally
        {
            Busy = false;
            await progress.CloseAsync();
            if (Live)
            {
                Rebuild(_all.Select(r => r.Addon));
                Result = Texts.LocalResult.FormatNoThrow(converted, rows.Length - converted - failed, failed);
                Refresh();
            }
        }
    }

    private Node Render(Row row)
    {
        void ToggleRow()
        {
            if (Busy) return;
            if (!_selected.Add(row.Addon)) _selected.Remove(row.Addon);
            Refresh();
        }
        return ActionRow(_selected.Contains(row.Addon), ToggleRow, Thumbnail(row.Addon), Caption(row.Addon.Name, row.Metadata),
            T(row.Label, !row.Ready ? "fa-tool-error" : row.Warning ? "fa-tool-warning" : "fa-tool-ok"));
    }

    protected override Node Build()
    {
        var one = _selected.Count == 1 ? _selected.First() : null;
        var side = Box("fa-stack fa-side-actions fa-tool-scroll",
            ActionButton(Texts.LocalConvert, () => Run(() => ConvertAsync(text =>
                Dialogs.ConfirmAsync(Texts.WorkshopToLocal, text, true, Lifetime))),
                !Busy && Rows.Any(r => r.Ready && _selected.Contains(r.Addon)), true),
            ActionButton(Texts.LocalSelect, () =>
            {
                _selected.Clear();
                _selected.UnionWith(Rows.Where(r => r.Ready).Select(r => r.Addon));
                Refresh();
            }, !Busy),
            ActionButton(Texts.LocalRemove, () => Rebuild(_all.Select(r => r.Addon).Except(_selected)), !Busy && _selected.Count != 0),
            ActionButton(Texts.LocalClear, () => { _search = ""; _filter = 0; Rebuild([]); }, !Busy),
            ActionButton(Texts.LocateAddon, () => Locate(one), !Busy && one != null),
            ActionButton(Texts.OpenWorkshopPage, () => { if (one?.PublishedFileId is { } id) OpenPage(id); },
                !Busy && one?.PublishedFileId != null));
        if (Result != null) side.Children.Add(T(Result, "fa-selectable"));
        return WindowBody(ToolWindowHeader(Icons.Drive, Texts.WorkshopToLocal, Texts.ToolHelpWorkshopToLocal,
                action: ActionButton(Texts.Refresh, () => Rebuild(_all.Select(r => r.Addon)), !Busy)),
            Box("fa-inline", ActionButton(Texts.LocalAdd, () => Run(async () =>
            {
                if (await PickMany(Texts.LocalAdd) is { } picked) Preselect(picked);
            }), !Busy), ActionButton(Texts.LocalAddFailed, AddFailed, !Busy)),
            Box("fa-inline", SearchBox(Texts.LocalSearch, _search, q => Filter(q, _filter), enabled: !Busy),
                Combo(Texts.Filter, [Texts.LocalAll, Texts.LocalReady, Texts.LocalUnavailable, Texts.LocalBlocked],
                    _filter, i => Filter(_search, i))),
            T(Texts.LocalSummary.FormatNoThrow(_all.Length, _all.Count(r => r.Ready), _selected.Count), "fa-tool-muted"),
            Box("fa-tool-split", Rows.Length == 0 ? Empty(Icons.Drive, _all.Length == 0 ? Texts.LocalStart : Texts.LocalEmpty)
                : (_list ??= new(r => r.Addon.Id, Render, 58)).View(Rows.ToArray()), side));
    }
}
