using Row = FireAxe.AwAUIApp.Services.AddonDependencyTreeViewModel.DependencyTreeRow;
using Graph = FireAxe.AddonDependencyGraph;
using AwAUI;
using AwAUI.UI;
using AwAUI.Platform;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Services;
using FireAxe.Resources;
using C = AwAUI.Controls;
using Icons = FireAxe.AwAUIApp.Theme.FireAxeIcons;

namespace FireAxe.AwAUIApp.Views;

internal sealed partial class AddonDependencyTreeWindow(LibraryTools tools) : LibraryToolWindow(tools)
{
    private const int RowHeight = 58;
    private readonly ScrollController _scroll = new() { ScrollAnchoring = false };
    private readonly Ref<Element> _focus = new();
    private ToolList<Row>? _list;
    internal AddonDependencyTreeViewModel Model { get; } = new(tools.Session.Library);
    internal Row? Selected { get; private set; }

    internal void FocusOn(OpenDependencyTreeMessage message)
    {
        if (!Live) return;
        Model.Focus(message.FocusAddon);
        Reset();
    }

    private void Reset()
    {
        Selected = null;
        _scroll.JumpTo(0, 0);
        Refresh();
    }

    private void Select(Row row)
    {
        Selected = row;
        _focus.Current?.Focus();
        int index = Model.VisibleRows.IndexOf(row);
        double top = index * RowHeight;
        double height = _scroll.ViewportSize.Height;
        if (top < _scroll.OffsetY) _scroll.JumpTo(0, top);
        else if (top + RowHeight > _scroll.OffsetY + height)
            _scroll.JumpTo(0, Math.Max(0, top + RowHeight - height));
        Refresh();
    }

    private void NavigateTree(KeyEvent e)
    {
        if (e.Modifiers != KeyModifiers.None || e.Key is not ("ArrowLeft" or "ArrowRight" or "ArrowUp" or "ArrowDown")) return;
        e.StopPropagation();
        e.PreventDefault();
        var rows = Model.VisibleRows;
        if (rows.Count == 0) return;
        if (Selected is not { } row || !rows.Contains(row)) { Select(rows[0]); return; }
        int index = rows.IndexOf(row);
        switch (e.Key)
        {
            case "ArrowRight":
                if (!row.IsExpanded) Model.Expand(row);
                else if (index + 1 < rows.Count && rows[index + 1].Parent == row) Select(rows[index + 1]);
                break;
            case "ArrowLeft":
                if (row.IsExpanded) Model.Collapse(row);
                else if (row.Parent != null) Select(row.Parent);
                break;
            case "ArrowUp" when index > 0: Select(rows[index - 1]); break;
            case "ArrowDown" when index + 1 < rows.Count: Select(rows[index + 1]); break;
        }
        Refresh();
    }

    internal void Unlink(Graph.Edge edge, DependencyUnlinkMode mode)
    {
        if (!Live || edge.Dependent.Root != Library || !edge.Dependent.IsValid ||
            Graph.SyncSource(edge.Dependent, edge.DependencyId) != edge.SyncSourceAddon) return;
        if (edge.IsSyncedFromSource && mode == DependencyUnlinkMode.DirectOnly) return;
        Edit(() => Graph.UnlinkDependency(edge.Dependent, edge.DependencyId, mode));
        Model.Refresh();
        Reset();
    }

    private async Task ChooseUnlink(Graph.Edge edge)
    {
        var mode = DependencyUnlinkMode.DirectOnly;
        if (edge.SyncSourceAddon is { } source)
        {
            var message = Texts.DependencyEdge.FormatNoThrow(edge.Dependent.Name,
                AddonDependencyTreeViewModel.NameOf(edge.Dependency, edge.DependencyId))
                + "\n\n" + Texts.DependencyWarning.FormatNoThrow(source.Name);
            mode = await Dialogs.ShowDialogAsync<DependencyUnlinkMode>(
                new("dependency-unlink", Texts.DependencyUnlink, 520, 160, 320, 120, Library, HostWindow, CompactDialog: true),
                close => new UnlinkDialog(State, message, close), Lifetime);
        }
        Unlink(edge, mode);
    }

    internal (int Links, int Nodes) CleanBroken()
    {
        (int Links, int Nodes) result = default;
        if (!Live || !Model.CanClean) return result;
        Edit(() => result = Graph.CleanupDanglingDependencies(Library));
        Model.Refresh();
        Reset();
        return result;
    }

    private async Task CleanupBroken()
    {
        if (!await Dialogs.ConfirmAsync(Texts.Warning, Texts.DependencyConfirm.FormatNoThrow(Model.MissingCount),
            true, Lifetime) || !Live) return;
        var result = CleanBroken();
        await Dialogs.ShowMessageAsync(Texts.DependencyCleanup,
            Texts.DependencyResult.FormatNoThrow(result.Links, result.Nodes), Lifetime);
    }

    private Node Render(Row row)
    {
        var line = ActionRow(Selected == row, () => Select(row));
        if (row.ShowGuide)
        {
            // Keep controls visible even on long chains at the minimum window width.
            line.Children.Add(Box("fa-dependency-guide fa-depth-" + Math.Min(row.Depth, 9)));
        }
        line.Children.Add(row.CanExpand ? Branch(row.Name, row.IsExpanded, () =>
        {
            Model.ToggleExpand(row);
            Select(row);
        }) : Box("fa-tree-space"));
        line.Children.Add(row.HasAddon ? Thumbnail(row.Addon, Texts.DependencyLocate)
            : MissingPreview());
        line.Children.Add(DependencyCaption(row.Name, row.ChildCount, row.PathText));
        var actions = Box("fa-dependency-actions", T(row.StatusText, "fa-badge " + (row.IsMissing ? "status-missing" :
            row.IsEnabledState ? "status-on" : row.IsBlockedState ? "status-blocked" : "status-off")));
        if (row.IsSyncedFromSource) actions.Children.Add(T(Texts.DependencySync, "fa-badge badge-accent"));
        if (row.IsCycle) actions.Children.Add(T(Texts.DependencyCycle, "fa-badge badge-danger"));
        if (row.HasAddon)
        {
            var toggle = ActionButton(row.ToggleText, () =>
            {
                Edit(row.Toggle);
                if (Selected != null && !Model.VisibleRows.Contains(Selected)) Selected = null;
                Refresh();
            }, content: Box("fa-inline", Icons.Make(row.IsDisabledState ? Icons.Enabled : Icons.Disabled, 14), T(row.ToggleText, "")));
            toggle.Class = "fa-action fa-row-action";
            actions.Children.Add(toggle);
        }
        if (row.Link is { } edge)
        {
            var unlink = ActionButton(Texts.DependencyUnlink, () => Run(() => ChooseUnlink(edge)),
                content: Box("fa-inline", Icons.Make(Icons.Dismiss, 14), T(Texts.DependencyUnlink, "")));
            unlink.Class = "fa-action fa-row-action";
            actions.Children.Add(Tip(row.Hint!, unlink));
        }
        line.Children.Add(actions);
        return line;
    }

    protected override Node Build()
    {
        var page = WindowBody(ToolWindowHeader(Icons.DependencyBranch, Texts.DependencyTree, Texts.ToolHelpDependencyTree,
            action: Box("fa-inline", ActionButton(Texts.Refresh, () => { Model.Refresh(); Reset(); },
                content: Box("fa-inline", Icons.Make(Icons.Sync, 16), T(Texts.Refresh, ""))),
                ActionButton(Texts.DependencyCleanup, () => Run(CleanupBroken), Model.CanClean,
                    content: Box("fa-inline", Icons.Make(Icons.Broom, 16), T(Texts.DependencyCleanup, ""))))),
            Box("fa-tool-card", Box("fa-inline",
                Tabs([Texts.DependencyReverse, Texts.DependencyForward], Model.Direction, i => { Model.Direction = i; Reset(); }),
                Box("fa-grow"), Tip(Model.Summary, Clip(Model.Summary, true))),
                Box("fa-inline", SearchBox(Texts.DependencySearch, Model.Search, s => { Model.Search = s; Reset(); }, true),
                    Combo(Texts.DependencyTree, [Texts.DependencyAll, Texts.DependencyActive, Texts.DependencyIssues],
                        Model.Filter, i => { Model.Filter = i; Reset(); }))));
        if (Model.HasFocus)
            page.Children.Add(Box("fa-inline fa-dependency-focus", Icons.Make(Icons.DependencyBranch, 16),
                Box("fa-grow", Clip(Model.FocusText)), ActionButton(Texts.DependencyLibrary, () => { Model.ClearFocus(); Reset(); })));
        bool filtered = Model.HasActiveFilterOrSearch;
        var tree = Box("fa-tool-page", Model.IsEmpty
            ? Empty(Icons.DependencyBranch, filtered ? Texts.DependencyNoMatches + "\n" + Texts.DependencyNoMatchesHint
                : Texts.DependencyLibraryEmpty + "\n" + Texts.DependencyLibraryHint)
            : (_list ??= new(r => r, Render, RowHeight)).View(Model.VisibleRows.ToArray(), scroll: _scroll));
        tree.TabIndex = 0;
        tree.Ref = _focus;
        tree.AriaLabel = Texts.DependencyTree;
        tree.OnKeyDownCapture = NavigateTree;
        page.Children.Add(tree);
        return page;
    }

    private sealed partial class UnlinkDialog(AppState state, string message, Action<DependencyUnlinkMode> close)
        : ToolWindowContent(state)
    {
        protected override void Accept() => Escape();
        private void Finish(DependencyUnlinkMode mode) => CloseDialog(() => close(mode));
        protected override void Escape() => Finish(DependencyUnlinkMode.DirectOnly);
        protected override Node Build() => DialogBody(Texts.DependencyUnlink, FireAxeDialogSemantic.Warning, message, null,
            DialogButton(Texts.DependencySource, () => Finish(DependencyUnlinkMode.RemoveFromSource)),
            DialogButton(Texts.DependencyLocal, () => Finish(DependencyUnlinkMode.DisableRefSyncAndRemove)),
            DialogButton(Texts.Cancel, Escape, primary: true));
    }
}
