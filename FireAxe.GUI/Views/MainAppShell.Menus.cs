using AwAUI.Svg;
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
    internal enum MenuKind { None, File, Tools, Operations, Help, Sort, Context, New, Enable, Disable, More }
    internal MenuKind CurrentMenu { get; private set; }
    internal bool Pinned { get; private set; }
    private readonly Ref<Element>[] _anchors = [.. Enum.GetValues<MenuKind>().Select(_ => new Ref<Element>())];
    private readonly Ref<Element> _menuPanel = new();
    private IDisposable? _pendingMenu;
    private Point _contextPoint;
    private bool _keyboardMenu;
    private double _measuredHeight;
    private readonly List<(Ref<Element> Ref, int Column, Action Run, bool HasChildren)> _entries = [];
    private bool TwoColumns => CurrentMenu == MenuKind.Tools && _windowWidth >= 560;

    private void Hover(MenuKind kind)
    {
        _pendingMenu?.Dispose();
        if (Pinned || CurrentMenu == kind || HasDialog) return;
        _pendingMenu = Root!.Clock!.Schedule(TimeSpan.FromMilliseconds(CurrentMenu == MenuKind.None ? 180 : 80),
            () => OpenMenu(kind, false));
    }

    private void LeaveMenu()
    {
        _pendingMenu?.Dispose();
        if (Pinned || CurrentMenu == MenuKind.None || _keyboardMenu) return;
        _pendingMenu = Root!.Clock!.Schedule(TimeSpan.FromMilliseconds(160), () => DismissMenu());
    }

    private void DismissMenu(bool restore = false)
    {
        _pendingMenu?.Dispose();
        var last = CurrentMenu;
        CurrentMenu = MenuKind.None;
        Pinned = _keyboardMenu = false;
        if (restore) _anchors[(int)last].Current?.Focus();
        if (last != MenuKind.None) Invalidate();
    }

    private bool AnchorContains(Element? target) => target != null &&
        _anchors.Any(a => a.Current?.IsInclusiveAncestorOf(target) == true);

    private void OutsideMenu(PointerEvent e)
    {
        if (CurrentMenu != MenuKind.None && !AnchorContains(e.Target) &&
            _menuPanel.Current?.IsInclusiveAncestorOf(e.Target!) != true) DismissMenu();
    }

    internal void Context(Point p)
    {
        _contextPoint = p;
        OpenMenu(MenuKind.Context, true);
    }

    private void OpenMenu(MenuKind kind, bool pin)
    {
        _pendingMenu?.Dispose();
        _measuredHeight = 0;
        Pinned = pin;
        _keyboardMenu = false;
        CurrentMenu = kind;
        Invalidate();
        if (pin && kind != MenuKind.Sort)
            Root!.RequestAfterLayout(() => { if (CurrentMenu == kind) _entries.FirstOrDefault().Ref?.Current?.Focus(); });
    }

    private Div Trigger(MenuKind kind, string label)
    {
        var btn = Button(CurrentMenu == kind ? "fa-header-btn open" : "fa-header-btn", label, () =>
        {
            if (CurrentMenu == kind && Pinned) DismissMenu(true);
            else OpenMenu(kind, true);
        }, new TextBlock(label), Icons.Make(Icons.ArrowDown, 12));
        btn.Ref = _anchors[(int)kind];
        btn.OnPointerEnter = e => { if (e.PointerType == PointerType.Mouse && e.Buttons == PointerButtons.None) Hover(kind); };
        btn.OnPointerDown = _ => _pendingMenu?.Dispose();
        btn.OnPointerLeave = _ => LeaveMenu();
        return btn;
    }

    private Div Header()
    {
        var header = Box("fa-header",
            Box("fa-brand", Icons.Make(Icons.Folder, 22, "var(--fa-accent)"),
                new TextBlock("FireAxe Next") { Class = "fa-brand-title" }),
            Trigger(MenuKind.File, Texts.File), Trigger(MenuKind.Tools, Texts.Tools),
            Trigger(MenuKind.Operations, Texts.Operations), Trigger(MenuKind.Help, Texts.Help),
            Box("fa-grow"));
        if (UpdateHeader() is { } update)
        {
            if (!_closed && _windowWidth < 940) header.Class += " compact";
            header.Children.Add(update);
        }
        if (_closed) return header;
        var preview = Button("fa-icon-btn", Texts.DeploymentTitle, () => { if (CanPreviewDeployment) OpenPushPreview(); },
            Icons.Make(Icons.DeploymentPreview, 16));
        preview.AriaDisabled = !CanPreviewDeployment;
        header.Children.Add(Tip(DeploymentToolTip, preview));
        header.Children.Add(PushControls());
        return header;
    }

    private bool MenuKey(KeyEvent e)
    {
        if (CurrentMenu == MenuKind.None)
        {
            if (e.Key == "Escape") _pendingMenu?.Dispose();
            if (e.Key is not ("ArrowDown" or "ArrowUp") || !AnchorContains(e.Target)) return false;
            OpenMenu((MenuKind)Array.FindIndex(_anchors, a => a.Current?.IsInclusiveAncestorOf(e.Target!) == true), true);
            return true;
        }
        if (e.Key == "Escape")
        {
            if (CurrentMenu > MenuKind.Context) OpenMenu(MenuKind.Context, true);
            else DismissMenu(true);
            return true;
        }
        if (CurrentMenu == MenuKind.Sort || _entries.Count == 0) return false;
        if (e.Key is not ("ArrowDown" or "ArrowUp" or "ArrowRight" or "ArrowLeft" or "Enter" or "Tab" or "Home" or "End")) return false;
        _keyboardMenu = true;
        _pendingMenu?.Dispose();
        int active = _entries.FindIndex(t => t.Ref.Current?.IsFocused == true);
        int column = active < 0 ? 0 : _entries[active].Column;
        var items = _entries.Where(t => t.Column == column).ToList();
        int index = items.FindIndex(t => t.Ref.Current?.IsFocused == true);
        if (e.Key == "Enter" || e.Key == "ArrowRight" && active >= 0 && _entries[active].HasChildren)
        {
            if (active >= 0) _entries[active].Run();
            return true;
        }
        if (e.Key is "ArrowLeft" or "ArrowRight")
        {
            if (CurrentMenu > MenuKind.Context && e.Key == "ArrowLeft") OpenMenu(MenuKind.Context, true);
            else if (TwoColumns)
            {
                int target = e.Key == "ArrowRight" ? 1 : 0;
                var other = _entries.Where(t => t.Column == target).ToArray();
                if (other.Length != 0) other[Math.Clamp(index, 0, other.Length - 1)].Ref.Current?.Focus();
            }
            else if (CurrentMenu is >= MenuKind.File and <= MenuKind.Help)
                OpenMenu((MenuKind)(1 + ((int)CurrentMenu + (e.Key == "ArrowRight" ? 0 : 2)) % 4), true);
            return true;
        }
        int dir = e.Key == "ArrowUp" || (e.Key == "Tab" && e.Modifiers.HasFlag(KeyModifiers.Shift)) ? -1 : 1;
        if (index < 0 && dir < 0) index = 0;
        int next = e.Key == "Home" ? 0 : e.Key == "End" ? items.Count - 1 : (index + dir + items.Count) % items.Count;
        items[next].Ref.Current?.Focus();
        return true;
    }

    internal static Rect Place(Rect anchor, Size size, Size viewport, bool alignEnd = false)
    {
        var boundary = new Rect(default, viewport);
        var clip = new DetectOverflowOptions { Boundary = boundary, Padding = new SideValues(8) };
        var box = new Size(Math.Min(size.Width, Math.Max(0, viewport.Width - 16)), Math.Min(size.Height, Math.Max(0, viewport.Height - 16)));
        var result = PopperEngine.ComputePosition(anchor, box, new PopperEnvironment(boundary),
            alignEnd ? Placement.BottomEnd : Placement.BottomStart,
            [new OffsetMiddleware(4), new FlipMiddleware { Overflow = clip },
             new ShiftMiddleware { MainAxis = true, CrossAxis = true, Overflow = clip }]);
        return new Rect(Math.Clamp(result.X, 8, Math.Max(8, viewport.Width - box.Width - 8)),
            Math.Clamp(result.Y, 8, Math.Max(8, viewport.Height - box.Height - 8)), box.Width, box.Height);
    }

    private void AddMenus(Div root)
    {
        _entries.Clear();
        if (CurrentMenu == MenuKind.None) return;
        var kind = CurrentMenu;
        var context = kind >= MenuKind.Context;
        var anchor = context ? new Rect(_contextPoint, new Size(0, 0)) :
            _anchors[(int)kind].Current?.GetBoundingClientRect() ?? default;
        float width = (float)(TwoColumns ? Math.Min(600, Math.Max(446, _windowWidth - 24)) : Math.Min(360, _windowWidth - 24));
        float maxHeight = (float)Math.Max(64, _windowHeight - 40);
        var content = Box(TwoColumns ? "fa-menu-content two-col" : "fa-menu-content");
        float estimate;
        if (kind == MenuKind.Sort)
        {
            content.Children.Add(SortControls(true));
            estimate = 3 * 32 + 2 * 8;
        }
        else estimate = PopulateMenu(content, kind, width);
        // Both flyouts have a 1px border. Their vertical padding is 6px and 12px respectively.
        estimate += context ? 14 : 26;
        float height = Math.Min(maxHeight, _measuredHeight > 0 ? (float)_measuredHeight : estimate);
        var bounds = Place(anchor, new Size(width, height),
            new Size((float)_windowWidth, (float)_windowHeight), kind == MenuKind.Sort);
        var popup = new Div
        {
            Key = kind, Role = Role.Menu, Ref = _menuPanel,
            Class = context ? "fa-context-menu" : "fa-menu-flyout",
            Style = FormattableString.Invariant($"left:{bounds.X}px;top:{bounds.Y}px;width:{bounds.Width}px;max-height:{maxHeight}px;"),
            OnPointerEnter = _ => { _pendingMenu?.Dispose(); _keyboardMenu = false; },
            OnPointerLeave = _ => LeaveMenu()
        };
        popup.Children.Add(new DismissableLayer
        {
            Active = true,
            OnPointerDownOutside = e => { if (AnchorContains(e.Target)) e.PreventDefault(); },
            OnFocusOutside = e => { if (AnchorContains(e.Target) || !Pinned || kind == MenuKind.Sort) e.PreventDefault(); },
            OnDismiss = reason => { if (CurrentMenu == kind) DismissMenu(reason == DismissReason.EscapeKey); },
            Children = new NodeList([content])
        });
        root.Children.Add(popup);
        Root!.RequestAfterLayout(() =>
        {
            if (!IsMounted || CurrentMenu != kind || _menuPanel.Current is not { } panel) return;
            double height = panel.GetBoundingClientRect().Height;
            if (height > 0 && Math.Abs(height - _measuredHeight) > .5) { _measuredHeight = height; Invalidate(); }
        });
    }

    private int PopulateMenu(Div host, MenuKind kind, float width)
    {
        var col = Box("fa-menu-col");
        host.Children.Add(col);
        int column = 0, height = 0, tallest = 0;
        float innerWidth = width - (kind >= MenuKind.Context ? 14 : 26);
        float columnWidth = TwoColumns ? (innerWidth - 16) / 2 : innerWidth;
        // Match .fa-menu-col's 2px gap, including disabled rows skipped by keyboard navigation.
        void Add(Node node, int pixels)
        {
            col.Children.Add(node);
            height += pixels + (height == 0 ? 0 : 2);
            tallest = Math.Max(tallest, height);
        }
        void Divider() => Add(Box("fa-menu-divider"), 13);
        void Group(string title) => Add(new TextBlock(title) { Class = "fa-menu-group-header" }, 22);
        void Entry(string text, SvgDocument icon, Action? action = null, string gesture = "", bool enabled = true,
            MenuKind sub = MenuKind.None, bool mark = false)
        {
            var reference = new Ref<Element>();
            void Run()
            {
                if (!enabled) return;
                if (sub != MenuKind.None) { OpenMenu(sub, true); return; }
                DismissMenu();
                if (action != null) Guard(action);
            }
            var graphic = Box("fa-entry-icon", Icons.Make(icon, 16));
            if (mark || text == Texts.ConflictIgnoreManager)
                graphic.Children.Add(Icons.Make(mark ? Icons.SelectionMark : Icons.Ignore, 9, null, "fa-selection-mark"));
            var button = Button(enabled ? "fa-menu-entry" : "fa-menu-entry disabled", text, Run,
                Box("fa-menu-entry-left", graphic, new TextBlock(text) { Class = "fa-menu-label" }));
            button.Ref = reference;
            button.Role = Role.MenuItem;
            button.AriaDisabled = !enabled;
            if (gesture.Length != 0) button.Children.Add(new TextBlock(gesture) { Class = "fa-menu-gesture" });
            if (sub != MenuKind.None) button.Children.Add(Icons.Make(Icons.ArrowRight, 12));
            if (enabled) _entries.Add((reference, column, Run, sub != MenuKind.None));
            else button.TabIndex = -1;
            // Allow for padding, the icon and its gap, and any trailing shortcut or submenu arrow.
            float labelWidth = columnWidth - 20 - 16 - 10 -
                (sub != MenuKind.None ? 26 : gesture.Length != 0 ? 14 + 7 * gesture.Length : 0);
            int rowHeight = 34;
            if (_measuredHeight == 0 && text.Length * 14 > labelWidth)
            {
                // Estimate half/full-width glyphs at 13.5px. Wrapped lines use 20px plus 6px padding per edge.
                int pixels = text.Sum(c => c <= 127 ? 7 : 14);
                int lines = (int)Math.Ceiling(pixels / Math.Max(1, labelWidth));
                rowHeight = Math.Max(rowHeight, lines * 20 + 12);
            }
            Add(button, rowHeight);
        }

        bool has = Selected.Count != 0;
        bool open = !_closed && !_leaving;
        string SelectedLabel(string label) => $"{label} {Texts.HintSelectedItems}";
        switch (kind)
        {
            case MenuKind.File:
                Entry(Texts.OpenDirectory, Icons.Folder, () => _ = PickFolderAndOpenAsync(), "Ctrl+O");
                Entry(Texts.CloseDirectory, Icons.FolderClose, CloseLibrary, enabled: open);
                Divider();
                Entry(Texts.Import, Icons.Import, ScanRoot, enabled: open);
                Entry(Texts.ImportAddonRootFile, Icons.FileImport, ImportRootFile, enabled: open);
                Divider();
                Entry(Texts.Settings, Icons.Sliders, OpenSettingsWindow, "Ctrl+,");
                break;
            case MenuKind.Tools:
                Group(Texts.ToolsGroupCommon);
                Entry(Texts.ProblemList, Icons.Warning, OpenProblemListWindow, enabled: open);
                Entry(Texts.DownloadList, Icons.Download, OpenDownloads, enabled: open);
                Entry(Texts.DeploymentTitle, Icons.DeploymentPreview, OpenPushPreview, enabled: CanPreviewDeployment);
                Entry(Texts.TagManager, Icons.Tag, OpenTagManager, enabled: open);
                Divider();
                Group(Texts.ToolsGroupWorkshop);
                Entry(Texts.WorkshopToLocal, Icons.Drive, () => ConvertLocal([]), enabled: open);
                Entry(Texts.IgnoredWorkshopUpdates, Icons.Ignore, OpenIgnored, enabled: open);
                Entry(Texts.WorkshopVpkFinder, Icons.Search, OpenFinder, enabled: open);
                if (TwoColumns) { column = 1; height = 0; col = Box("fa-menu-col"); host.Children.Add(col); }
                else Divider();
                Group(Texts.ToolsGroupAnalysis);
                Entry(Texts.VpkConflictList, Icons.Conflict, OpenConflictListWindow, enabled: open);
                Entry(Texts.ConflictIgnoreManager, Icons.Conflict, OpenConflictIgnoreManager, enabled: open);
                Entry(Texts.VpkResourceUsage, Icons.Chart, OpenResourceUsage, enabled: open);
                Entry(Texts.VpkDuplicateFinder, Icons.Duplicate, OpenDuplicateFinder, enabled: open);
                Entry(Texts.DependencyTree, Icons.DependencyBranch, () => OpenDependencyTreeWindow(), enabled: open);
                Divider();
                Group(Texts.ToolsGroupMaintenance);
                Entry(Texts.FileCleaner, Icons.Broom, OpenCleaner, enabled: open);
                Entry(Texts.AddonNameAutoSetter, Icons.Wand, OpenAutoName, enabled: open);
                Entry(Texts.FileNameFixer, Icons.Edit, OpenFixer, enabled: open);
                break;
            case MenuKind.Operations:
                Entry(Texts.Push, Icons.ArrowUpCircle, Push, "Ctrl+P", open && !IsPushing);
                Entry(Texts.Check, Icons.CheckCircle, TriggerRootCheck, enabled: open);
                Entry(Texts.ClearCaches, Icons.Broom, ClearCaches, enabled: open);
                Entry(Texts.RandomlySelect, Icons.Shuffle, () => Randomize(false), enabled: open);
                Entry(SelectedLabel(Texts.RandomlySelect), Icons.Shuffle, () => Randomize(true), enabled: has, mark: true);
                Entry(Texts.DeleteRedundantVpkFiles, Icons.Delete, () => CleanRedundant(false), enabled: open);
                Entry(SelectedLabel(Texts.DeleteRedundantVpkFiles), Icons.Delete, () => CleanRedundant(true), enabled: has, mark: true);
                Entry(Texts.ExportSelectedItemsAsAddonRootFile, Icons.FileExport, ExportSelected, enabled: has);
                Entry(Texts.DeleteAddonsWithMissingFiles, Icons.FileMissing, () => CleanMissing(false), enabled: open);
                Entry(SelectedLabel(Texts.DeleteAddonsWithMissingFiles), Icons.FileMissing, () => CleanMissing(true), enabled: has, mark: true);
                break;
            case MenuKind.Help:
                if (_checking) Entry(Texts.CancelUpdateCheck, Icons.Dismiss, () => _checker?.Cancel());
                else Entry(Texts.CheckForUpdates, Icons.Sync, CheckUpdates);
                Entry(Texts.CheckForAnnouncements, Icons.Announcement, () => ReadAnnouncements(true));
                Entry(Texts.OpenLogDirectory, Icons.Log, () => OpenInExplorer(_session.Profile.LogsDirectory));
                Divider();
                Entry(Texts.AboutApp, Icons.Info, OpenAbout);
                Entry(Texts.OpenSourceLicenses, Icons.Log, OpenLicenses);
                Divider();
                Add(new TextBlock(PushShortcutHelp) { Class = "fa-menu-gesture" }, 16);
                break;
            case MenuKind.Context:
                Entry(Texts.Refresh, Icons.Sync, () => Refresh());
                Divider();
                Entry(Texts.New, Icons.Add, sub: MenuKind.New);
                Entry(Texts.CreateRefAddonsBasedOnSelectedAddons, Icons.Link, CreateRefs, enabled: has, mark: true);
                Divider();
                Entry(Texts.Enable, Icons.Enabled, () => SetEnabled(true), enabled: has);
                Entry(Texts.Disable, Icons.Disabled, () => SetEnabled(false), enabled: has);
                Entry(Texts.EnableRecursively, Icons.EnableRecursive, enabled: has, sub: MenuKind.Enable);
                Entry(Texts.DisableRecursively, Icons.DisableRecursive, enabled: has, sub: MenuKind.Disable);
                Divider();
                Entry(Texts.Move, Icons.Cut, StartMove, "Ctrl+X", has);
                Entry(Texts.MoveHere, Icons.MoveHere, () => MoveNodesHere(_movingNodes), "Ctrl+V", _movingNodes.Count > 0);
                Entry(Texts.CancelMove, Icons.Dismiss, CancelMove, enabled: _movingNodes.Count > 0);
                Divider();
                Entry(Texts.Delete, Icons.Delete, () => DeleteNodes(Selected, false), "Delete", has);
                Entry(Texts.PermanentDelete, Icons.DeleteForever, () => DeleteNodes(Selected, true), "Shift+Delete", has);
                Divider();
                Entry(Texts.More, Icons.More, sub: MenuKind.More);
                break;
            case MenuKind.New:
                Entry(Texts.Group, Icons.Folder, NewNode<AddonGroup>);
                Entry(Texts.ReferenceAddon, Icons.Link, NewNode<RefAddonNode>);
                Entry(Texts.WorkshopAddon, Icons.Steam, NewWorkshop);
                Entry(Texts.WorkshopCollection, Icons.Collection, NewCollection);
                break;
            case MenuKind.Enable:
            case MenuKind.Disable:
                bool on = kind == MenuKind.Enable;
                Entry(on ? Texts.EnableGroupsOnly : Texts.DisableGroupsOnly, on ? Icons.Folder : Icons.FolderClose,
                    () => Recursive(on, true), enabled: Selected.Any(n => n is AddonGroup));
                Entry(on ? Texts.EnableAllItems : Texts.DisableAllItems, on ? Icons.Enabled : Icons.Disabled, () => Recursive(on, false));
                break;
            case MenuKind.More:
                var workshop = Targets(true).OfType<WorkshopVpkAddon>().ToArray();
                void Update(bool? value) => Edit(() => { foreach (var n in workshop) n.IsAutoUpdate = value; });
                Entry(Texts.SetAutoUpdateStrategyToDefaultRecursively, Icons.Sliders, () => Update(null), enabled: workshop.Length != 0);
                Entry(Texts.SetAutoUpdateStrategyToEnabledRecursively, Icons.Sync, () => Update(true), enabled: workshop.Length != 0);
                Entry(Texts.SetAutoUpdateStrategyToDisabledRecursively, Icons.Ignore, () => Update(false), enabled: workshop.Length != 0);
                Entry(Texts.OpenWorkshopPage, Icons.Steam, () =>
                {
                    foreach (var n in workshop) if (n.PublishedFileId is ulong id) OpenWorkshop(id);
                }, enabled: workshop.Any(n => n.PublishedFileId.HasValue));
                Entry(Texts.ConvertToLocalAddon, Icons.Drive, () => ConvertLocal(Selected), enabled: Selected.Any(n => n is WorkshopVpkAddon));
                break;
        }
        return tallest;
    }
}
