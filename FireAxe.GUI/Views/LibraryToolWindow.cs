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

internal sealed record LibraryTools(LibrarySession Session, AppState State, ThumbnailCacheService Thumbs,
    Action<AddonNode> Locate, IAppWindowRouter Windows);

internal abstract partial class LibraryToolWindow(LibraryTools tools) : ToolWindowContent(tools.State)
{
    protected AddonRoot Library { get; } = tools.Session.Library;
    protected AppSettings Settings => tools.Session.Settings;
    protected LibraryTools Tools => tools;
    protected override IDialogService FileDialogs => Dialogs;
    protected AwAuiDialogService Dialogs => new(Platform, tools.Windows, HostWindow, Library);
    protected Task<IReadOnlyList<AddonNode>?> PickMany(string title) =>
        tools.Windows.ShowDialogAsync<IReadOnlyList<AddonNode>>(
            new("node-picker-multiple", title, 750, 700, 600, 480, Library, HostWindow),
            close => new AddonNodePickerWindow(tools, title, true, close), Lifetime);

    protected void Persist(Action change)
    {
        if (!Live) return;
        try
        {
            ErrorText = null;
            change();
            Library.Save();
            tools.State.NotifyChanged();
        }
        catch (Exception ex) { ErrorText = ObjectExplanationManager.Default.Get(ex, ExceptionExplanationScene.Input); }
        Refresh();
    }
    protected bool Live => !Disposed && Library.IsValid;

    protected void Locate(AddonNode? node)
    {
        if (Live && node is { IsValid: true, IsPendingDeletion: false } && node.Root == Library)
            tools.Locate(node);
    }

    protected Node Thumbnail(AddonNode? node, string? label = null) => LocateButton(node, tools.Thumbs, Locate, tools.Session.IsSandbox, label);

    protected void Edit(Action change)
    {
        if (!Live) return;
        try
        {
            ErrorText = null;
            AutoPushCoordinator.Edit(Library, change);
            Library.Save();
        }
        catch (Exception ex) { ErrorText = ObjectExplanationManager.Default.Get(ex, ExceptionExplanationScene.Notice); }
        Refresh();
    }

    internal void Toggle(AddonNode node)
    {
        if (node.Root == Library && node.IsValid && !node.IsPendingDeletion
            && node is not WorkshopVpkAddon { IsNonVpkArchiveOnly: true })
            Edit(() => node.IsEnabled = !node.IsEnabled);
    }

    protected void ConflictEdit(Action change)
    {
        Edit(change);
        if (Live) Run(() => Library.CheckVpkAddonConflictsAsync().WaitAsync(Lifetime));
    }

    protected void SetRules(IEnumerable<string> rules)
    {
        if (!Live) return;
        Settings.CustomVpkConflictIgnoreRules = rules.ToArray();
        Run(() => { Settings.Save(); return Task.CompletedTask; });
    }

    protected static Div Tabs(string[] labels, int selected, Action<int> select)
    {
        var strip = Box("fa-tab-strip");
        for (int i = 0; i < labels.Length; ++i)
        {
            int index = i;
            var button = ActionButton(labels[i], () => select(index));
            button.Class = i == selected ? "fa-tab-item active" : "fa-tab-item";
            button.Key = i;
            strip.Children.Add(button);
        }
        return strip;
    }

    protected static Div SearchBox(string placeholder, string? query, Action<string> change,
        bool clear = false, bool enabled = true)
    {
        var box = Box("fa-inline fa-grow", Icons.Make(Icons.Search, 16),
            new Input { Class = "fa-tool-field", AriaLabel = placeholder, Placeholder = placeholder,
                Disabled = !enabled, Value = query ?? "", OnInput = e => change(e.Value) });
        if (clear && !string.IsNullOrEmpty(query))
            box.Children.Add(Tip(Texts.ClearSearch, ActionButton(Texts.ClearSearch, () => change(""),
                content: Icons.Make(Icons.Dismiss, 14))));
        return box;
    }

    protected static Div BusyIndicator(string text) => Box("fa-inline", Box("fa-spinner"), T(text, "fa-tool-muted"));

    protected static Div Empty(AwAUI.Svg.SvgDocument icon, string message) =>
        Box("fa-inspector-empty fa-tool-list", Icons.Make(icon, 36), T(message, "fa-tool-muted"));

    protected static TextBlock Clip(string? value, bool secondary = false) =>
        T(value, secondary ? "fa-tool-muted fa-tool-clipped fa-selectable" : "fa-tool-clipped fa-selectable");

    protected static Div Caption(string title, string? detail) => Box("fa-stack fa-grow", Clip(title), Clip(detail, true));

    protected static Div ActionRow(bool selected, Action action, params Node[] children)
    {
        var row = Box(selected ? "fa-tool-row fa-selected-row" : "fa-tool-row", children);
        row.OnClick = e => { e.StopPropagation(); action(); };
        row.TabIndex = 0;
        row.OnKeyDown = e =>
        {
            if (e.Key is not ("Enter" or " ")) return;
            e.PreventDefault();
            e.StopPropagation();
            action();
        };
        return row;
    }
}
