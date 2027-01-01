using AwAUI;
using AwAUI.Controls.Primitives;
using AwAUI.Platform;
using AwAUI.UI;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Services;
using FireAxe.AwAUIApp.Theme;
using FireAxe.Resources;
using FireAxe.ViewModels;
using C = AwAUI.Controls;
using Icons = FireAxe.AwAUIApp.Theme.FireAxeIcons;

namespace FireAxe.AwAUIApp.Views;

internal sealed partial class MainAppShell
{
    private enum TagList { Filter, Coverage }
    private readonly Dictionary<TagList, Func<object?, Node>> _tagTemplates = [];
    private void SetConflictIgnore(IEnumerable<VpkAddon> addons, bool value)
    {
        Edit(() => { foreach (var addon in addons) addon.IsConflictCheckIgnored = value; });
        RunConflictCheck();
    }

    private async void RunConflictCheck()
    {
        try { await _session.Library.CheckVpkAddonConflictsAsync().WaitAsync(_lifetime.Token); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Error(ex); }
    }

    private sealed record TagRow(string Name, bool Checked);
    private static object TagKey(object? value) => ((TagRow)value!).Name;

    private void SetTag(string tag, bool add) => Edit(() =>
    {
        if (add) _session.Library.AddCustomTag(tag);
        foreach (var n in Selected.Where(n => n.IsValid && !n.IsPendingDeletion && n.Root == _session.Root))
        {
            if (add) n.AddTag(tag); else n.RemoveTag(tag);
        }
    });

    private Node TagEditor()
    {
        void Add()
        {
            var tag = _tag.Trim();
            if (tag.Length == 0) return;
            _tag = "";
            SetTag(tag, true);
        }
        return Box("fa-inline", new C.AutoCompleteBox
        {
            Class = "fa-inline-input", Text = _tag, ItemsSource = _session.Library.CustomTags.ToArray(),
            TextChanged = s => _tag = s
        }, ActionButton(Texts.BatchPanelAdd, Add));
    }

    private Node RenderTag(TagList mode, object? value)
    {
        var tag = (TagRow)value!;
        var row = mode == TagList.Coverage
            ? Pair(tag.Name, ActionButton(tag.Checked ? Texts.BatchPanelRemove : Texts.BatchPanelComplete,
                () => SetTag(tag.Name, !tag.Checked)))
            : Check(tag.Name, tag.Checked, add =>
            {
                if (add) _selectedTags.Add(tag.Name); else _selectedTags.Remove(tag.Name);
                Refresh(true);
            });
        row.Key = tag.Name;
        return row;
    }

    private void AddTags(Div target, TagList mode, IEnumerable<TagRow> source)
    {
        var items = source.ToArray();
        if (items.Length <= 100)
        {
            foreach (var item in items) target.Children.Add(RenderTag(mode, item));
            return;
        }
        if (!_tagTemplates.TryGetValue(mode, out var template))
            _tagTemplates[mode] = template = item => RenderTag(mode, item);
        target.Children.Add(new C.ItemsRepeater
        {
            Class = "fa-picker-items", ItemsSource = items, ItemKey = TagKey, ItemTemplate = template,
            ItemHeight = mode == TagList.Coverage ? 38 : 30
        });
    }

    private void OpenTagEditor(AddonNode[] nodes)
    {
        if (nodes.Length == 0) return;
        _toolWindows.OpenOrActivate(new("tag-editor-" + string.Join('-', nodes.Select(node => node.Id).Order()),
            Texts.TagEditor, 400, 600, 340, 380, _session.Root), () => new AddonTagEditorWindow(Tools, nodes));
    }

    private Node TagSection(AddonNode node) => Box("fa-card",
        Button("fa-section-header", Texts.TagEditor, () => OpenTagEditor([node]), Heading(Texts.Tags), Icons.Make(Icons.Edit, 16)),
        Value(node.TagsInHierarchy.Any() ? string.Join(", ", node.TagsInHierarchy) : Texts.Empty));

    private Div BatchPanel()
    {
        var nodes = Selected.Where(n => n.IsValid && !n.IsPendingDeletion && n.Root == _session.Root).ToArray();
        var enabled = nodes.Count(n => n.IsEnabled);
        var groups = nodes.OfType<AddonGroup>().Count();
        var workshop = nodes.OfType<WorkshopVpkAddon>().Count();
        var references = nodes.OfType<RefAddonNode>().Count();
        var vpks = nodes.OfType<VpkAddon>().ToArray();
        var panel = Box("fa-inspector batch", Box("fa-card",
            Heading(Texts.BatchPanelTitle.FormatNoThrow(nodes.Length)),
            Value(Texts.BatchPanelComposition.FormatNoThrow(workshop, nodes.Length - groups - workshop - references, groups, references)),
            Value(Texts.BatchPanelSummary.FormatNoThrow(enabled, nodes.Length - enabled, ProductionText.Bytes(nodes.Sum(n => n.FileSize ?? 0)))),
            new TextBlock(string.Join(", ", nodes.Take(8).Select(n => n.Name)) + (nodes.Length > 8 ? "…" : "")) { Class = "fa-batch-preview" }));
        var state = Box("fa-card", Heading(Texts.BatchPanelState), Box("fa-inline equal",
            ActionButton(Texts.BatchPanelEnable, () => Recursive(true, false)),
            ActionButton(Texts.BatchPanelDisable, () => Recursive(false, false))));
        if (groups > 0) state.Children.Add(Box("fa-inline equal",
            ActionButton(Texts.BatchPanelGroupsOn, () => Recursive(true, true)),
            ActionButton(Texts.BatchPanelGroupsOff, () => Recursive(false, true))));
        void Adjust(int step) => Edit(() =>
        {
            foreach (var n in Selected) n.Priority = (int)Math.Clamp((long)n.Priority + step, int.MinValue, int.MaxValue);
        });
        void Apply()
        {
            if (int.TryParse(_priority, out var value)) Edit(() => { foreach (var n in Selected) n.Priority = value; });
        }
        state.Children.Add(Heading(Texts.BatchPanelPriority));
        state.Children.Add(Box("fa-inline", ActionButton("-1", () => Adjust(-1)), ActionButton("+1", () => Adjust(1)),
            new Input { Class = "fa-inline-input", Placeholder = Texts.BatchPanelPriority, Value = _priority,
                OnInput = e => _priority = e.Value, OnKeyDown = e => { if (e.Key == "Enter") Apply(); } },
            ActionButton(Texts.BatchPanelApply, Apply)));
        panel.Children.Add(state);

        var tags = Box("fa-card", Heading(Texts.BatchPanelTags), ActionButton(Texts.TagEditor, () => OpenTagEditor(nodes)), TagEditor());
        AddTags(tags, TagList.Coverage, nodes.SelectMany(n => n.Tags).GroupBy(t => t)
            .Select(g => new TagRow(g.Key, g.Count() == nodes.Length)));
        panel.Children.Add(tags);
        if (vpks.Length > 0)
        {
            void Ignore(bool ignore) => SetConflictIgnore(Selected.OfType<VpkAddon>(), ignore);
            panel.Children.Add(GroupActions(
                GroupAction(Texts.ConflictIgnoreAddon, Icons.Conflict, () => Ignore(true), vpks.Any(n => !n.IsConflictCheckIgnored)),
                GroupAction(Texts.ConflictIgnoreRestore, Icons.Checkmark, () => Ignore(false), vpks.Any(n => n.IsConflictCheckIgnored))));
        }
        panel.Children.Add(GroupActions(
            GroupAction(Texts.BatchPanelMove, Icons.Folder, StartMove),
            GroupAction(Texts.BatchPanelReference, Icons.Link, CreateRefs),
            GroupAction(Texts.BatchPanelConvert, Icons.Sync, () => ConvertLocal(Selected))));
        panel.Children.Add(GroupActions(
            GroupAction(Texts.BatchPanelRecycle, Icons.Delete, () => DeleteNodes(Selected, false)),
            GroupAction(Texts.BatchPanelDelete, Icons.Delete, () => DeleteNodes(Selected, true), danger: true)));
        return panel;
    }
}
