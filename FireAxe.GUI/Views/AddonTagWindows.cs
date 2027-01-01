using System.Collections.Specialized;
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

internal sealed partial class AddAddonTagWindow(LibraryTools tools, string title, string initial,
    Action<string> finish, Func<string, bool> duplicate, bool suggest = true) : LibraryToolWindow(tools)
{
    private ToolList<string>? _list;
    private readonly Ref<Element> _field = new();
    internal string Draft { get; set; } = initial;
    protected override void OnMount()
    {
        base.OnMount();
        if (!suggest) Root!.RequestAfterLayout(() => { _field.Current?.Focus(); (_field.Current as InputElement)?.SelectAll(); });
    }

    protected override void Escape()
    {
        if (suggest) base.Escape();
        else CloseDialog(() => finish(""));
    }

    internal string[] Existing { get; } = AddonTags.BuiltInTags.Concat(tools.Session.Library.CustomTags).Distinct().ToArray();
    protected override void Accept()
    {
        ErrorText = Draft.Length == 0 ? Texts.InputCannotBeEmptyMessage : duplicate(Draft) ? Texts.TagNameExistMessage : null;
        if (ErrorText == null && Live)
        {
            string name = Draft;
            CloseDialog(() => finish(name));
        }
        else Refresh();
    }
    private Node Row(string tag) => ActionRow(tag == Draft, () => { Draft = tag; Refresh(); }, Clip(tag));
    protected override Node Build()
    {
        if (!suggest)
            return DialogBody(title, FireAxeDialogSemantic.Confirm, Texts.InputTagNameMessage,
                new Input { Ref = _field, Class = "fa-inline-input", Value = Draft, AriaLabel = Texts.InputTagNameMessage,
                    OnInput = e => Draft = e.Value },
                DialogButton(Texts.Ok, Accept, primary: true), DialogButton(Texts.Cancel, Escape));
        var body = WindowBody(ToolWindowHeader(Icons.Tag, title));
        body.Children.Add((_list ??= new(tag => tag, Row, 34)).View(Existing.ToArray()));
        body.Children.Add(T(Texts.InputTagNameMessage));
        body.Children.Add(new C.AutoCompleteBox { Class = "fa-inline-input", Text = Draft,
            ItemsSource = Existing, TextChanged = s => Draft = s });
        body.Children.Add(Box("fa-tool-footer", ActionButton(Texts.Ok, Accept, primary: true), ActionButton(Texts.Cancel, Escape)));
        return body;
    }
}

internal abstract partial class TagWindow(LibraryTools tools, AddonNode[]? targets) : LibraryToolWindow(tools)
{
    private readonly HashSet<string> _selected = [];
    private ToolList<string>? _list;
    private bool Manager => targets == null;
    private IEnumerable<AddonNode> Nodes => (targets ?? []).Where(n => n.IsValid && n.Root == Library && !n.IsPendingDeletion);
    private IEnumerable<string> Tags => Manager ? Library.CustomTags : Nodes.SelectMany(n => n.Tags).Distinct();

    protected override void OnMount()
    {
        base.OnMount();
        if (Manager) Library.RefreshCustomTags();
        ((INotifyCollectionChanged)Library.CustomTags).CollectionChanged += Changed;
        foreach (var node in targets ?? []) ((INotifyCollectionChanged)node.Tags).CollectionChanged += Changed;
        Library.DescendantNodeDestroyed += Removed;
    }
    private void Removed(AddonNode node)
    {
        if (!Manager && targets!.Contains(node)) Post(() => { if (!Nodes.Any()) Escape(); else Refresh(); });
    }
    private void Changed(object? sender, NotifyCollectionChangedEventArgs e) => Post(() =>
    {
        _selected.IntersectWith(Tags);
        Refresh();
    });
    protected override void Cleanup()
    {
        ((INotifyCollectionChanged)Library.CustomTags).CollectionChanged -= Changed;
        foreach (var node in targets ?? []) ((INotifyCollectionChanged)node.Tags).CollectionChanged -= Changed;
        Library.DescendantNodeDestroyed -= Removed;
    }

    internal void Select(string name)
    {
        if (!_selected.Add(name)) _selected.Remove(name);
        Refresh();
    }

    internal void Add(string name) => Persist(() =>
    {
        if (Manager) Library.AddCustomTag(name);
        else foreach (var node in Nodes) node.AddTag(name);
    });

    internal void Rename(string old, string name) => Persist(() =>
    {
        Library.RenameCustomTag(old, name);
        _selected.Remove(old);
        _selected.Add(name);
    });

    private async Task InputAsync(string? old = null)
    {
        string title = old != null ? Texts.RenameTag : Manager ? Texts.NewTag : Texts.AddTag;
        bool Duplicate(string value) => Manager ? old == null && Library.CustomTags.Contains(value)
            : Nodes.All(node => node.Tags.Contains(value));
        var name = await Tools.Windows.ShowDialogAsync<string>(Manager
            ? new AppWindowSpec("add-tag", title, 400, 160, 320, 120, Library, HostWindow, CompactDialog: true)
            : new("add-tag", title, 400, 520, 340, 380, Library, HostWindow),
            close => new AddAddonTagWindow(Tools, title, old ?? "", close, Duplicate, !Manager), Lifetime);
        if (!Live || string.IsNullOrEmpty(name) || name == old) return;
        if (old == null) Add(name);
        else Rename(old, name);
    }

    internal void Move(int delta) => Persist(() =>
    {
        void Shift(IList<string> tags, Action<int, int> move)
        {
            var order = tags.Where(_selected.Contains).ToArray();
            if (delta > 0) Array.Reverse(order);
            foreach (var tag in order)
            {
                int i = tags.IndexOf(tag);
                if (i >= 0 && (uint)(i + delta) < (uint)tags.Count) move(i, i + delta);
            }
        }
        if (Manager) Shift(Library.CustomTags, (a, b) => Library.MoveCustomTag(a, b));
        else foreach (var node in Nodes) Shift(node.Tags, (a, b) => node.MoveTag(a, b));
    });

    internal void Remove(bool completely) => Persist(() =>
    {
        foreach (var tag in _selected.ToArray())
        {
            if (!Manager) { foreach (var node in Nodes) node.RemoveTag(tag); }
            else if (completely) Library.RemoveCustomTagCompletely(tag);
            else Library.RemoveCustomTag(tag);
        }
        _selected.Clear();
    });

    private Node Row(string tag) => ActionRow(_selected.Contains(tag), () => Select(tag), Clip(tag));

    protected override Node Build()
    {
        var tags = Tags.ToArray();
        var any = _selected.Count > 0;
        var side = Box("fa-stack fa-side-actions fa-tool-scroll",
            ActionButton(Manager ? Texts.New : Texts.Add, () => Run(() => InputAsync())));
        if (Manager) side.Children.Add(ActionButton(Texts.Rename,
            () => Run(() => InputAsync(_selected.Single())), _selected.Count == 1));
        else side.Children.Add(ActionButton(Texts.Delete, () => Remove(false), any));
        side.Children.Add(ActionButton(Texts.MoveUp, () => Move(-1), any));
        side.Children.Add(ActionButton(Texts.MoveDown, () => Move(1), any));
        if (Manager)
        {
            side.Children.Add(ActionButton(Texts.Delete, () => Remove(false), any));
            side.Children.Add(Tip(Texts.DeleteTagCompletelyTip, ActionButton(Texts.DeleteCompletely, () => Run(async () =>
            {
                if (await Dialogs.ConfirmAsync(Texts.ConfirmDelete, Texts.ConfirmDeleteTagCompletely, true, Lifetime))
                    Remove(true);
            }), any)));
        }
        var header = Manager ? ToolWindowHeader(Icons.Tag, Texts.TagManager, Texts.ToolHelpTagManager,
            action: ActionButton(Texts.Refresh, () => Persist(Library.RefreshCustomTags)))
            : ToolWindowHeader(Icons.Tag, Texts.TagEditor, status: targets!.Length == 1
                ? Texts.TagsOf.FormatNoThrow(targets[0].Name) : Texts.BatchPanelTitle.FormatNoThrow(targets.Length));
        return WindowBody(header, Box("fa-tool-split", tags.Length == 0
            ? Empty(Icons.Tag, Manager ? Texts.ToolEmptyTagManager : Texts.Empty)
            : (_list ??= new(tag => tag, Row, 36)).View(tags), side));
    }
}

internal sealed partial class AddonTagManagerWindow(LibraryTools tools) : TagWindow(tools, null);
internal sealed partial class AddonTagEditorWindow(LibraryTools tools, AddonNode[] nodes) : TagWindow(tools, nodes);
