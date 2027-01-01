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

internal sealed partial class AddonNodePickerWindow(LibraryTools tools, string title, bool multiple,
    Action<IReadOnlyList<AddonNode>> finish, AddonNode? exclude = null) : LibraryToolWindow(tools)
{
    private static WeakReference<AddonGroup>? _last;
    private AddonGroup? _group;
    private ToolList<AddonNode>? _list;
    private readonly HashSet<AddonNode> _selected = [];
    private string _query = "";
    private int _kind;
    internal AddonNode[] Rows { get; private set; } = [];

    protected override void OnMount()
    {
        base.OnMount();
        if (_last != null && _last.TryGetTarget(out var last) && Available(last)) _group = last;
        Library.DescendantNodeDestroyed += Removed;
        Library.DescendantNodeCreated += Created;
        Filter("");
    }

    private void Removed(AddonNode node) => Post(() =>
    {
        _selected.Remove(node);
        if (_group == node) Navigate(null);
        else Filter(_query);
    });

    private void Created(AddonNode node) => Post(() => Filter(_query));

    protected override void Cleanup()
    {
        Library.DescendantNodeDestroyed -= Removed;
        Library.DescendantNodeCreated -= Created;
    }

    private bool Available(AddonNode n) => n != exclude && n.IsValid && !n.IsPendingDeletion && n.Root == Library;
    private void Navigate(AddonGroup? group)
    {
        _group = group;
        _last = group == null ? null : new(group);
        Filter("");
    }

    internal void Filter(string query, int? kind = null)
    {
        _query = query;
        _kind = kind ?? _kind;
        IEnumerable<AddonNode> source = query.Length != 0 || _kind != 0 ? Library.GetDescendants()
            : _group == null ? Library.Nodes : ((IAddonNodeContainer)_group).Nodes;
        Rows = source.Where(n => Available(n) && (n.NodePath.Contains(query, StringComparison.OrdinalIgnoreCase)
            || n.TagsInHierarchy.Any(t => t.Contains(query, StringComparison.OrdinalIgnoreCase))
            || n is WorkshopVpkAddon w && w.PublishedFileId.ToString()!.Contains(query))
            && _kind switch
            {
                1 => n is WorkshopVpkAddon, 2 => n is LocalVpkAddon, 3 => n is AddonGroup,
                4 => n is RefAddonNode, _ => true
            }).ToArray();
        Refresh();
    }

    internal void Select(AddonNode node)
    {
        if (!Available(node)) return;
        if (!multiple) _selected.Clear();
        if (!_selected.Add(node)) _selected.Remove(node);
        Refresh();
    }

    internal void Confirm()
    {
        var selected = _selected.Where(Available).ToArray();
        if (Live && selected.Length != 0) finish(selected);
    }
    protected override void Accept() => Confirm();

    private Node Row(AddonNode node)
    {
        var selected = _selected.Contains(node);
        var check = Box("fa-inline", new C.CheckBox
        {
            AriaLabel = node.Name, IsChecked = selected,
            IsCheckedChanged = value => { if (value is bool next && next != _selected.Contains(node)) Select(node); }
        });
        check.OnClick = e => e.StopPropagation();
        check.OnKeyDown = e => { if (e.Key == " ") e.StopPropagation(); };
        var row = ActionRow(selected, () => Select(node), check, T(node.Name), Box("fa-grow", Clip(node.NodePath, true)));
        if (node is AddonGroup group)
            row.Children.Add(ActionButton(Texts.Open, () => Navigate(group), content: Icons.Make(Icons.Folder, 16)));
        return row;
    }

    protected override Node Build() => WindowBody(ToolWindowHeader(Icons.Search, title, status: _group?.NodePath ?? Texts.RootGroup),
        Box("fa-inline", ActionButton(Texts.RootGroup, () => Navigate(null)),
            SearchBox(Texts.Search, _query, value => Filter(value), true),
            Combo(Texts.Filter, [Texts.All, Texts.QuickFilterWorkshop, Texts.QuickFilterLocal, Texts.QuickFilterGroup,
                Texts.QuickFilterReference], _kind, i => Filter(_query, i))),
        Rows.Length == 0 ? Empty(Icons.Search, Texts.Empty)
            : (_list ??= new(n => n.Id, Row, 46)).View(Rows.ToArray()),
        Box("fa-tool-footer", ActionButton(Texts.Confirm, Confirm, _selected.Count != 0, true), ActionButton(Texts.Cancel, Escape)));
}
