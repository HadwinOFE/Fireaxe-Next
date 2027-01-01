using static FireAxe.AwAUIApp.Services.VpkDuplicateFinderViewModel;
using AwAUI;
using AwAUI.UI;
using AwAUI.Platform;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Services;
using FireAxe.Resources;
using C = AwAUI.Controls;
using Icons = FireAxe.AwAUIApp.Theme.FireAxeIcons;

namespace FireAxe.AwAUIApp.Views;

internal sealed partial class VpkDuplicateFinderWindow(LibraryTools tools) : LibraryToolWindow(tools)
{
    private sealed record Entry(DuplicateGroupModel Group, DuplicateModModel? Mod);
    private readonly HashSet<string> _collapsed = [];
    private ToolList<Entry>? _list;
    private Entry[] _rows = [];
    internal VpkDuplicateFinderViewModel Model { get; } = new(tools.Session.Library);

    protected override void OnMount()
    {
        base.OnMount();
        Model.Changed += Changed;
    }

    protected override void Cleanup()
    {
        Model.Changed -= Changed;
        Model.Dispose();
    }

    private int _queued;
    private void Changed()
    {
        if (Interlocked.Exchange(ref _queued, 1) != 0) return;
        Post(() =>
        {
            Interlocked.Exchange(ref _queued, 0);
            if (Model.Busy) Refresh();
            else Rebuild();
        });
    }

    private void Rebuild()
    {
        var rows = new List<Entry>();
        foreach (var group in Model.Groups)
        {
            rows.Add(new(group, null));
            if (!_collapsed.Contains(group.Hash))
                rows.AddRange(group.Mods.Select(mod => new Entry(group, mod)));
        }
        _rows = rows.ToArray();
        Refresh();
    }

    internal Task Scan()
    {
        _collapsed.Clear();
        _rows = [];
        return Model.StartAsync();
    }

    private Node Row(Entry entry)
    {
        var group = entry.Group;
        if (entry.Mod is not { } mod)
        {
            void Expand()
            {
                if (!_collapsed.Add(group.Hash)) _collapsed.Remove(group.Hash);
                Rebuild();
            }
            return ActionRow(false, Expand, Branch(group.Header, !_collapsed.Contains(group.Hash), Expand),
                T(group.Header, "fa-value fa-grow"), Tip(group.Hash, T(group.Prefix, "fa-tool-muted fa-selectable")));
        }
        var node = mod.Node;
        return Box("fa-tool-row", Box("fa-tree-space"), Thumbnail(node, Texts.DependencyLocate),
            Box("fa-stack fa-grow", Tip(mod.Item.FilePath ?? "", Clip(mod.Item.Name)),
                Box("fa-inline", T(mod.Status, node?.IsEnabledInHierarchy == true ? "fa-tool-ok" : "fa-tool-muted"),
                    Clip(mod.Item.NodePath, true))),
            ActionButton(node?.IsEnabled == true ? Texts.Disable : Texts.Enable, () =>
            {
                if (node != null) Toggle(node);
                Rebuild();
            }, node != null),
            ActionButton(Texts.ShowInFileExplorer, () =>
            {
                if (mod.RevealPath is { } path) Run(() => new AwAuiLauncherService(Platform, Settings, Dialogs).RevealAsync(
                    Tools.Session.CheckImportPath(path), Lifetime));
            }, mod.CanReveal), ActionButton(Texts.DependencyLocate, () => Locate(node), node != null));
    }

    protected override Node Build()
    {
        var actions = Box("fa-inline");
        if (Model.Busy) actions.Children.Add(BusyIndicator(Texts.SearchingMessage));
        actions.Children.Add(ActionButton(Model.StartText, () => Run(Scan), !Model.Busy, true));
        if (Model.Busy) actions.Children.Add(ActionButton(Texts.Cancel, Model.Cancel));
        var panel = Box("fa-tool-card");
        if (Model.Busy)
        {
            panel.Children.Add(Tip(Model.Stage ?? "", Clip(Model.Stage)));
            panel.Children.Add(new C.ProgressBar { Maximum = 1, Value = Model.Fraction });
        }
        if (Model.HasReport)
        {
            panel.Children.Add(T(Model.Summary, Model.Report?.SkippedFiles.Length > 0 ? "fa-tool-warning" : "fa-value"));
            panel.Children.Add(T(Texts.VpkDuplicateSafety, "fa-tool-muted"));
        }
        panel.Children.Add(Box("fa-inline", SearchBox(Texts.VpkDuplicateSearch, Model.Search,
            s => { Model.Search = s; Rebuild(); }, enabled: Model.HasReport)));
        return WindowBody(ToolWindowHeader(Icons.Duplicate, Texts.VpkDuplicateFinder, Texts.ToolHelpVpkDuplicateFinder,
            action: actions), panel, Model.Prompt != null ? Empty(Icons.Duplicate, Model.Prompt) :
                (_list ??= new(r => (r.Group.Hash, r.Mod?.Item.AddonId), Row, 66)).View(_rows));
    }
}
