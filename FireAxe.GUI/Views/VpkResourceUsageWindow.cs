using AwAUI;
using AwAUI.UI;
using AwAUI.Platform;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Services;
using FireAxe.Resources;
using C = AwAUI.Controls;
using Icons = FireAxe.AwAUIApp.Theme.FireAxeIcons;

namespace FireAxe.AwAUIApp.Views;

internal sealed partial class VpkResourceUsageWindow(LibraryTools tools) : LibraryToolWindow(tools)
{
    private ToolList<VpkResourceUsageRow>? _leaderboard;
    private ToolList<UsageTagFilterItem>? _tags;
    private ToolList<string>? _assets;
    internal VpkResourceUsageViewModel Model { get; } = new(tools.Session.Library);

    protected override void OnMount()
    {
        base.OnMount();
        Model.Changed += Changed;
        Run(Model.Scan);
    }

    private int _queued;
    private void Changed()
    {
        if (Interlocked.Exchange(ref _queued, 1) == 0)
            Post(() => { Interlocked.Exchange(ref _queued, 0); Refresh(); });
    }

    protected override void Cleanup()
    {
        Model.Changed -= Changed;
        Model.Dispose();
    }

    private Node UsageCard(VpkResourceUsageRow row)
    {
        var badges = Box("fa-inline");
        if (!row.Usage.Failed) badges.Children.Add(T(row.CompositeBadge, "fa-tool-badge"));
        badges.Children.Add(T(row.Risk, row.High ? "fa-tool-error" : row.Warning ? "fa-tool-warning" : "fa-tool-muted"));
        var right = Box("fa-stack", badges);
        if (row.Usage.IsMapAddon) right.Children.Add(T(Texts.UsageMap, "fa-tool-badge"));
        var card = ActionRow(Model.Selected == row, () => { Model.Selected = row; Refresh(); },
            Box("fa-stack fa-grow", Box("fa-inline", Thumbnail(row.Target.Addon, Texts.DependencyLocate), Caption(row.Name, row.Group), right),
                T(row.Metrics, "fa-tool-muted")));
        if (!row.Active) card.Class = Model.Selected == row
            ? "fa-tool-row fa-selected-row fa-usage-off" : "fa-tool-row fa-usage-off";
        return card;
    }

    private Node TagFilter() => new C.Flyout
    {
        Trigger = Box(Model.HasSelectedTags ? "fa-inline fa-tool-badge" : "fa-inline",
            Clip(Model.TagFilterButtonText), Icons.Make(Icons.ArrowDown, 12)),
        TriggerAriaLabel = Model.TagFilterButtonText,
        Placement = AwAUI.Controls.Primitives.Placement.BottomStart, IsEnabled = Model.HasTagOptions,
        Content = Box("fa-stack fa-usage-tags",
            Box("fa-inline", Combo(Texts.UsageTagAll, Model.TagMatchModes, Model.TagMatchMode, i => Model.TagMatchMode = i),
                ActionButton(Texts.UsageTagClear, Model.ClearTagSelection, Model.HasSelectedTags)),
            (_tags ??= new(t => (t.Tag, t.UntaggedOnly), Tag, 34)).View(Array.AsReadOnly(Model.TagFilterItems)))
    };

    private Node Tag(UsageTagFilterItem tag) => Check(tag.Label, tag.IsSelected, b => tag.IsSelected = b);

    private static readonly string[] Colors = ["fa-cat0", "fa-cat1", "fa-cat2", "fa-cat3", "fa-cat4", "fa-cat5"];

    private static Node Breakdown(VpkResourceUsageRow row)
    {
        var bar = Box("fa-usage-bar");
        var legend = Box("fa-inline fa-wrap");
        foreach (var item in row.AssetLegend)
        {
            int i = item.CategoryIndex;
            if (!item.Empty)
            {
                var segment = Box(Colors[i] + " fa-usage-segment");
                segment.AriaLabel = item.Label;
                // Only the six chart segments have data-dependent sizes.
                var part = Box("fa-usage-part", Tip(item.Label, segment));
                part.Key = i;
                part.Style = FormattableString.Invariant($"flex-grow:{row.Ratio(i) * 100:F4};");
                bar.Children.Add(part);
            }
            var entry = Box("fa-inline fa-usage-legend", Box(Colors[i] + " fa-usage-dot"),
                T(item.Label, item.Empty ? "fa-tool-muted fa-grow" : "fa-value fa-grow"));
            entry.Key = i;
            legend.Children.Add(entry);
        }
        return row.HasAnyAssets ? Box("fa-stack", T(row.Breakdown), bar, legend)
            : Box("fa-stack", T(row.Breakdown), legend);
    }

    private static Node DetailLine(string line) => T(line, "fa-tool-muted fa-selectable");

    private Node AssetDetails(string title, string toggle, bool canExpand, Action expand, string[] items)
    {
        var header = Box("fa-inline", T(title, "fa-value fa-grow"));
        if (canExpand) header.Children.Add(ActionButton(toggle, () => { expand(); Refresh(); }));
        var section = Box("fa-stack", header);
        if (items.Length > 5)
            section.Children.Add((_assets ??= new(s => s, DetailLine, 54)).View(items, "fa-asset-list"));
        else for (int i = 0; i < items.Length; i++)
        {
            var line = DetailLine(items[i]);
            line.Key = i;
            section.Children.Add(line);
        }
        return section;
    }

    internal Task<bool> CopySummary() => Model.Selected is { } row
        ? new AwAuiClipboardService(Platform).SetTextAsync(row.Details, Lifetime) : Task.FromResult(false);

    private Node Detail(VpkResourceUsageRow row)
    {
        var details = Box("fa-tool-scroll fa-stack", T(row.FullName, "fa-value fa-selectable"),
            T(row.Stats, "fa-tool-muted"), T(row.CompositeSummary, "fa-tool-muted"), Breakdown(row),
            AssetDetails(row.TexturesHeader, row.TexturesToggleText, row.CanExpandTextures,
                row.ToggleTexturesExpanded, row.VisibleTextures),
            AssetDetails(row.ModelsHeader, row.ModelsToggleText, row.CanExpandModels,
                row.ToggleModelsExpanded, row.VisibleModels));
        details.Key = row.Target.Addon.Id;
        return Box("fa-tool-card fa-tool-page",
            Box("fa-inline fa-wrap", ActionButton(Texts.DependencyLocate, () => Locate(row.Target.Addon)),
                ActionButton(row.ActionText, () => Edit(Model.Toggle)), ActionButton(Texts.UsageCopy, () => Run(CopySummary))),
            details);
    }

    protected override Node Build()
    {
        var panel = WindowBody(ToolWindowHeader(Icons.Chart, Texts.VpkResourceUsage, Texts.ToolHelpVpkResourceUsage,
            action: Model.Busy ? Box("fa-inline", Box("fa-spinner"), ActionButton(Texts.Cancel, Model.Cancel))
                : ActionButton(Texts.UsageScan, () => Run(Model.Scan))));
        if (Model.Busy) panel.Children.Add(new C.ProgressBar { Maximum = 100, Value = Model.Percent });
        panel.Children.Add(Box("fa-inline fa-wrap",
            Combo(Model.Scopes[0], Model.Scopes, Model.Scope, i => Run(() => Model.ChangeScope(i))),
            Combo(Model.Filters[0], Model.Filters, Model.Filter, i => Model.Filter = i), TagFilter(),
            SearchBox(Texts.UsageSearch, Model.Search, s => Model.Search = s),
            Combo(Model.Sorts[0], Model.Sorts, Model.Sort, i => Model.Sort = i)));
        panel.Children.Add(T(Model.Summary, "fa-value fa-selectable"));
        if (Model.Stale) panel.Children.Add(T(Texts.UsageRefresh, "fa-tool-warning"));
        // A new view lets ItemsRepeater refresh visible activation/selection state without copying the ranking.
        var columns = Box("fa-tool-split", Model.ShowEmpty ? Empty(Icons.Chart, Texts.UsageEmpty)
            : (_leaderboard ??= new(r => r.Target.Addon.Id, UsageCard, 106)).View(Array.AsReadOnly(Model.Rows), "fa-leaderboard"));
        if (Model.Selected != null) columns.Children.Add(Detail(Model.Selected));
        panel.Children.Add(columns);
        return panel;
    }
}
