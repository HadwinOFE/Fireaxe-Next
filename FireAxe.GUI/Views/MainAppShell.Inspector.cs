using AwAUI.Svg;
using AwAUI;
using AwAUI.Controls.Primitives;
using AwAUI.Platform;
using AwAUI.UI;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Services;
using FireAxe.AwAUIApp.Theme;
using FireAxe.Resources;
using FireAxe.Views;
using FireAxe.ViewModels;
using C = AwAUI.Controls;
using Icons = FireAxe.AwAUIApp.Theme.FireAxeIcons;

namespace FireAxe.AwAUIApp.Views;

internal sealed partial class MainAppShell
{
    private readonly Ref<Element> _editRef = new();
    private string? _editing;
    private string _draft = "", _tag = "", _priority = "";
    private bool _advanced, _dependencies, _conflicts;
    private AddonNode? _inspected;
    private VpkAddonInfo? _info;

    private void ResetEditors()
    {
        _editing = null;
        _draft = _tag = _priority = "";
        _advanced = _dependencies = _conflicts = false;
    }

    private static TextBlock Heading(string label) => new(label) { Class = "fa-section-title" };
    private static TextBlock Value(object? value) => new(value?.ToString() ?? "") { Class = "fa-selectable fa-value" };

    private static Div GroupAction(string label, SvgDocument icon, Action action, bool enabled = true, bool danger = false)
    {
        var button = Button("fa-action-btn" + (danger ? " danger" : "") + (enabled ? "" : " disabled"),
            label, () => { if (enabled) action(); }, Icons.Make(icon, 16), new TextBlock(label));
        button.AriaDisabled = !enabled;
        if (!enabled) button.TabIndex = -1;
        return button;
    }

    private static Div GroupActions(params Node?[] actions)
    {
        var group = Box("fa-action-group");
        foreach (var action in actions)
        {
            if (action == null) continue;
            if (group.Children.Count > 0) group.Children.Add(Box("fa-action-divider"));
            group.Children.Add(action);
        }
        return group;
    }

    private Div Section(string label, bool open, Action change, Func<Node> content)
    {
        var panel = Box("fa-card", Button("fa-section-header", label, () => { change(); Invalidate(); },
            new TextBlock(label), Icons.Make(open ? Icons.ArrowDown : Icons.ArrowRight, 14)));
        if (open) panel.Children.Add(content());
        return panel;
    }

    private void BeginRename(AddonNode n)
    {
        if (n is not WorkshopVpkAddon { IsNonVpkArchiveOnly: true }) BeginEdit(Texts.Rename, n.Name);
    }

    private void BeginEdit(string label, string value)
    {
        _editing = label;
        _draft = value;
        Invalidate();
        Root?.RequestAfterLayout(() => _editRef.Current?.Focus());
    }

    private Node Inline(string label, string text, Action<string> change, bool title = false)
    {
        if (_editing != label)
            return Button(title ? "fa-name" : "fa-edit", label, () => BeginEdit(label, text),
                new TextBlock(text.Length == 0 ? Texts.Null : text), Icons.Make(Icons.Edit, 14));
        void Commit()
        {
            if (_editing != label) return;
            try
            {
                change(_draft);
                _editing = null;
                _session.Library.Save();
                Refresh();
            }
            catch (Exception ex) { Notify(Explanations.Get(ex, ExceptionExplanationScene.Input), NoticeKind.Warning); }
        }
        var input = new Input
        {
            Ref = _editRef, Class = "fa-inline-input", AriaLabel = label, Value = _draft,
            Placeholder = label == Texts.ItemId ? Texts.InputPublishedFileIdHint : "",
            OnInput = e => _draft = e.Value,
            OnKeyDown = e =>
            {
                if (e.Key == "Escape") { _editing = null; Invalidate(); }
                else if (e.Key == "Enter") Commit();
                else return;
                e.PreventDefault();
                e.StopPropagation();
            }
        };
        return Box("fa-inline", input, Button("fa-icon-btn", Texts.Confirm, Commit, Icons.Make(Icons.Checkmark, 14)),
            Button("fa-icon-btn", Texts.Cancel, () => { _editing = null; Invalidate(); }, Icons.Make(Icons.Dismiss, 14)));
    }

    private void CheckNode(AddonNode node)
    {
        Guard(() =>
        {
            if (node is AddonGroup group) group.CheckDescendants();
            node.Check();
            Viewport.Refresh();
            Invalidate();
        });
    }

    private void Inspect(AddonNode? node)
    {
        if (_inspected == node) return;
        if (_inspected != null)
        {
            _inspected.PropertyChanged -= InspectChanged;
            ((System.Collections.Specialized.INotifyCollectionChanged)_inspected.Problems).CollectionChanged -= ProblemsChanged;
        }
        _inspected = node;
        _info = null;
        RefreshWorkshopDetails(node as WorkshopVpkAddon);
        if (node == null) return;
        node.PropertyChanged += InspectChanged;
        ((System.Collections.Specialized.INotifyCollectionChanged)node.Problems).CollectionChanged += ProblemsChanged;
        if (node is VpkAddon vpk && node is not WorkshopVpkAddon { IsNonVpkArchiveOnly: true })
            Guard(() => _info = vpk.RetrieveInfo());
    }

    private void ImageChanged() => Post(() => { Viewport.Refresh(); Invalidate(); });
    private void ProblemsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs args) => ImageChanged();
    private void InspectChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (sender is WorkshopVpkAddon w && args.PropertyName is nameof(WorkshopVpkAddon.PublishedFileId) or nameof(WorkshopVpkAddon.PublishedFileDetailsCache))
            Post(() =>
            {
                if (w != _inspected || !w.IsValid) return;
                if (args.PropertyName == nameof(WorkshopVpkAddon.PublishedFileId)) RefreshWorkshopDetails(w);
                else _publishedDetails = w.PublishedFileDetailsCache;
            });
        if (args.PropertyName is nameof(AddonNode.CustomImagePath) or nameof(AddonNode.CheckTask) or nameof(AddonNode.TagsInHierarchy)
            or nameof(WorkshopVpkAddon.DownloadItem) or nameof(WorkshopVpkAddon.SaveRawArchiveTask)
            or nameof(WorkshopVpkAddon.PublishedFileDetailsCache) or nameof(WorkshopVpkAddon.DownloadCheckTask))
            ImageChanged();
    }

    private Div Inspector()
    {
        var node = Selected.Count == 1 && Selected[0].IsValid && !Selected[0].IsPendingDeletion ? Selected[0] : null;
        Inspect(node);
        if (Selected.Count > 1) return BatchPanel();
        if (node == null)
            return Box("fa-inspector", Box("fa-inspector-empty", Icons.Make(Icons.Folder, 36, "var(--fa-text-disabled)"),
                new TextBlock(Texts.NoAddonSelectedHint)));
        bool archive = node is WorkshopVpkAddon { IsNonVpkArchiveOnly: true };
        var panel = Box(archive ? "fa-inspector archive-only" : "fa-inspector single");
        panel.Key = node.Id;
        if (_state.Animations && _state.PropertyPanelAnimation) panel.Class += " fa-property-fade";
        var image = AddonCover.For(_thumbs, node, _session.IsSandbox, 250, animated: true);
        panel.Children.Add(Box("fa-cover-lg", image));
        panel.Children.Add(archive ? new TextBlock(node.Name) { Class = "fa-name fa-selectable" }
            : Inline(Texts.Rename, node.Name, name => node.Name = name, true));
        if (!archive)
        {
            panel.Children.Add(Pair(Texts.EnabledOrDisabled, AddonNodeEnableButton.Create(node, _state.Dark, Toggle)));
            panel.Children.Add(Box("fa-inline", new TextBlock(Texts.Priority),
                Inline(Texts.Priority, node.Priority.ToString(), value =>
                {
                    if (!int.TryParse(value, out int p)) throw new ArgumentException(Texts.ValueMustBeInteger);
                    node.Priority = p;
                }), new TextBlock(Texts.GlobalPriority), Value(node.PriorityInHierarchy)));
        }
        if (node.FileSize is long size) panel.Children.Add(Pair(Texts.FileSizeColon, Value(ProductionText.Bytes(size))));
        if (!archive)
            panel.Children.Add(GroupActions(
                GroupAction(Texts.Check, Icons.Sync, () => CheckNode(node)),
                GroupAction(Texts.ClearCaches, Icons.Broom, () =>
                {
                    Guard(() => { node.ClearCaches(); _thumbs.Clear(); _info = (node as VpkAddon)?.RetrieveInfo(); ImageChanged(); });
                }),
                GroupAction(Texts.ShowInFileExplorer, Icons.Folder, () => OpenInExplorer(node.FullFilePath))));
        if (node.CheckTask != null) panel.Children.Add(Box("fa-inline", Box("fa-spinner"), new TextBlock(Texts.Checking)));
        if (node.Problems.Count > 0)
        {
            var warning = Box("fa-warning-card", Heading(Texts.Problems));
            foreach (var problem in node.Problems)
                warning.Children.Add(new TextBlock(Explanations.Get(problem)) { Key = problem, Class = "fa-selectable fa-value" });
            panel.Children.Add(warning);
        }

        if (node is AddonGroup group)
            panel.Children.Add(Box("fa-card", Heading(Texts.Group), Pair(Texts.EnableStrategy, Combo(Texts.EnableStrategy,
                [Texts.Enum_AddonGroupEnableStrategy_None, Texts.Enum_AddonGroupEnableStrategy_Single,
                    Texts.Enum_AddonGroupEnableStrategy_SingleRandom, Texts.Enum_AddonGroupEnableStrategy_All],
                (int)group.EnableStrategy, i => Edit(() => group.EnableStrategy = (AddonGroupEnableStrategy)i)))));
        if (node is RefAddonNode reference) panel.Children.Add(ReferenceSection(reference));
        if (!archive && node is VpkAddon vpk) panel.Children.Add(VpkSection(vpk));
        if (node is WorkshopVpkAddon workshop) WorkshopSection(panel, workshop);
        if (archive) return panel;

        panel.Children.Add(TagSection(node));
        var graph = AddonDependencyGraph.Build(_session.Library);
        var reverse = graph.Dependents(node.Id).ToArray();
        string header = reverse.Length + node.DependentAddonIds.Count == 0 ? Texts.Dependencies :
            Texts.DependencyCounts.FormatNoThrow(node.DependentAddonIds.Count, reverse.Length);
        panel.Children.Add(Section(header, _dependencies, () => _dependencies = !_dependencies,
            () => DependencySection(node, graph, reverse)));
        var references = _session.Library.GetDescendants().OfType<RefAddonNode>().Where(n => n.SourceAddonId == node.Id).ToArray();
        if (references.Length > 0)
        {
            var links = Box("fa-card", Heading(Texts.Reference));
            AddLinks(links, references.Select(r => new LinkRow(r, r.Id, null)));
            panel.Children.Add(links);
        }
        panel.Children.Add(Pair(Texts.CreationTimeColon, Value(node.CreationTime)));
        panel.Children.Add(GroupAction(Texts.CustomizePreviewImage, Icons.ImageEdit, () => CustomizeImage(node)));
        panel.Children.Add(Section(Texts.AdvancedPanel, _advanced, () => _advanced = !_advanced, () =>
            Box("fa-stack", Pair("ID", Inline("ID", node.Id.ToString(), value =>
            {
                if (!Guid.TryParse(value, out var id) || id == Guid.Empty) throw new ArgumentException(Texts.InvalidGuid);
                node.Id = id;
            })), Value(Texts.ChangeIdNote))));
        return panel;
    }

    private Div VpkSection(VpkAddon vpk)
    {
        var info = Box("fa-card", Heading(Texts.VpkInfo));
        if (vpk is LocalVpkAddon { FormerPublishedFileId: ulong former }) info.Children.Add(Pair(Texts.FormerItemId, Value(former)));
        info.Children.Add(Pair(Texts.VersionColon, Value(_info?.Version)));
        info.Children.Add(Pair(Texts.TitleColon, Value(_info?.Title)));
        info.Children.Add(Pair(Texts.AuthorColon, Value(_info?.Author)));
        info.Children.Add(new TextBlock(Texts.DescriptionColon));
        info.Children.Add(Value(_info?.Description));
        info.Children.Add(Section(Texts.ConflictingDetails, _conflicts, () => _conflicts = !_conflicts, () =>
            Box("fa-stack", Check(Texts.ConflictIgnoreAddon, vpk.IsConflictCheckIgnored,
                v => SetConflictIgnore([vpk], v)),
                Value(string.Join("\n", vpk.ConflictingFilesWithAddonIds.Select(f => f.File))),
                ActionButton(Texts.VpkConflictList, OpenConflictListWindow))));
        return info;
    }

    private Node NodeLink(AddonNode? node, Guid id, Action? remove = null)
    {
        var row = Box("fa-node-link");
        row.Key = id;
        if (node == null)
        {
            row.Children.Add(Icons.Make(Icons.Warning, 16, "var(--fa-warning)"));
            row.Children.Add(Value($"{Texts.MissingAddon} (ID: {id})"));
        }
        else
        {
            row.Children.Add(Button("fa-jump", node.Name, () => LocateNode(node),
                AddonCover.For(_thumbs, node, _session.IsSandbox, 40), Value(node.Name)));
            row.Children.Add(AddonNodeEnableButton.Create(node, _state.Dark, Toggle));
        }
        if (remove != null) row.Children.Add(Button("fa-icon-btn", Texts.DependencyUnlink, remove, Icons.Make(Icons.Dismiss, 14)));
        return row;
    }

    private Div ReferenceSection(RefAddonNode r)
    {
        var card = Box("fa-card", Heading(Texts.Reference), new TextBlock(Texts.SourceColon));
        if (r.SourceAddonId == Guid.Empty) card.Children.Add(Value(Texts.Empty));
        else
        {
            _session.Library.TryGetNodeById(r.SourceAddonId, out var source);
            card.Children.Add(NodeLink(source, r.SourceAddonId, () => Edit(() => r.SourceAddonId = Guid.Empty)));
        }
        card.Children.Add(GroupAction(Texts.Set, Icons.Link, () => PickNode(r, n => r.SourceAddonId = n.Id)));
        card.Children.Add(Check(Texts.SyncTags, r.IsTagsSyncEnabled, v => Edit(() => r.IsTagsSyncEnabled = v)));
        card.Children.Add(Check(Texts.SyncDependencies, r.IsDependenciesSyncEnabled, v => Edit(() => r.IsDependenciesSyncEnabled = v)));
        return card;
    }

    private async void PickNode(AddonNode origin, Action<AddonNode> accept)
    {
        try
        {
            var target = await _toolWindows.ShowDialogAsync<AddonNode?>(new("node-picker", Texts.Select, 750, 700, 600, 480,
                _session.Root), close => new AddonNodePickerWindow(Tools, Texts.Select, false, nodes => close(nodes.Single()), origin),
                _lifetime.Token);
            if (!_disposed && target is { IsValid: true, IsPendingDeletion: false } && origin.IsValid &&
                !origin.IsPendingDeletion && origin.Root == target.Root && target.Root == _session.Root) Edit(() => accept(target));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Error(ex); }
    }

    private sealed record LinkRow(AddonNode? Target, Guid Id, AddonDependencyGraph.Edge? Edge, bool Reverse = false);
    private Func<object?, Node>? _linkTemplate;
    private static object LinkKey(object? value) => ((LinkRow)value!).Id;

    private void AddLinks(Div panel, IEnumerable<LinkRow> source)
    {
        var rows = source.ToArray();
        if (rows.Length <= 100)
        {
            foreach (var row in rows) panel.Children.Add(RenderLink(row));
            return;
        }
        panel.Children.Add(new C.ItemsRepeater
        {
            Class = "fa-picker-items", ItemsSource = rows, ItemKey = LinkKey,
            ItemTemplate = _linkTemplate ??= RenderLink, ItemHeight = rows[0].Reverse ? 120 : 48
        });
    }

    private Node RenderLink(object? item)
    {
        var row = (LinkRow)item!;
        if (row.Edge is not { } edge)
            return NodeLink(row.Target, row.Id, () => Edit(() => ((RefAddonNode)row.Target!).SourceAddonId = Guid.Empty));
        void Unlink() => Edit(() => AddonDependencyGraph.UnlinkDependency(edge.Dependent, edge.DependencyId,
            edge.IsSyncedFromSource ? DependencyUnlinkMode.DisableRefSyncAndRemove : DependencyUnlinkMode.DirectOnly));
        if (!row.Reverse) return NodeLink(edge.Dependency, edge.DependencyId, Unlink);
        var upstream = edge.Dependent;
        var status = upstream.IsEnabledInHierarchy ? Texts.DependencyOn : upstream.IsEnabled ? Texts.DependencyBlocked : Texts.DependencyOff;
        var line = Box("fa-stack", NodeLink(upstream, upstream.Id), Value(status + (edge.IsSyncedFromSource ? " · " + Texts.DependencySync : "")),
            Box("fa-inline", GroupAction(Texts.Disable, Icons.Disabled, () => Toggle(upstream), upstream.IsEnabled),
                ActionButton(Texts.DependencyUnlink, Unlink)));
        line.Key = row.Id;
        return line;
    }

    private Div DependencySection(AddonNode n, AddonDependencyGraph graph, AddonDependencyGraph.Edge[] reverse)
    {
        var body = Box("fa-stack", Heading(Texts.DependencyForward), Box("fa-wrap",
            GroupAction(Texts.Add, Icons.DependencyAdd, () => PickNode(n, item => n.AddDependentAddon(item.Id))),
            GroupAction(Texts.EnableAll, Icons.CheckCircle, () => Edit(() =>
                AutoPushCoordinator.Edit(n.Root, n.EnableAllDependencies))),
            GroupAction(Texts.DependencyView, Icons.DependencyBranch, () => OpenDependencyTreeWindow(n))));
        AddLinks(body, graph.Dependencies(n.Id).Select(edge => new LinkRow(edge.Dependency, edge.DependencyId, edge)));
        body.Children.Add(Heading(Texts.DependencyReverse));
        if (reverse.Length == 0) body.Children.Add(Value(Texts.DependencyEmpty));
        if (reverse.Any(graph.IsActive)) body.Children.Add(Value(reverse.Any(e => graph.IsActive(e) && !e.Dependent.IsEnabledInHierarchy)
            ? Texts.DependencyChainHint : Texts.DependencyActiveHint));
        AddLinks(body, reverse.Select(edge => new LinkRow(edge.Dependent, edge.Dependent.Id, edge, true)));
        return body;
    }

    private void CustomizeImage(AddonNode node) => _toolWindows.OpenOrActivate(
        new("custom-image-" + node.Id, Texts.CustomizePreviewImage, 600, 410, 460, 260, node.Root),
        () => new AddonNodeCustomizeImageWindow(Tools, node));
}
