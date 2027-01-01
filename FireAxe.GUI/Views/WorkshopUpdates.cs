using System.Collections.Specialized;
using System.ComponentModel;
using AwAUI;
using AwAUI.Controls.Primitives;
using AwAUI.Platform;
using AwAUI.UI;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Services;
using FireAxe.Resources;
using FireAxe.ViewModels;
using C = AwAUI.Controls;
using Icons = FireAxe.AwAUIApp.Theme.FireAxeIcons;

namespace FireAxe.AwAUIApp.Views;

internal sealed partial class WorkshopUpdatePromptWindow(AppState state, IReadOnlyList<string> names, Action<WorkshopUpdatePromptReply> close)
    : ToolWindowContent(state)
{
    private readonly Ref<Element> _later = new();
    protected override void OnMount()
    {
        base.OnMount();
        Root!.RequestAfterLayout(() => _later.Current?.Focus());
    }
    protected override void Escape() => close(WorkshopUpdatePromptReply.Later);
    protected override void Accept() => Escape();
    protected override Node Build()
    {
        var items = Box("fa-tool-scroll fa-settings-card", T(Texts.WorkshopUpdatesAvailableMessage.FormatNoThrow(names.Count)));
        for (int i = 0; i < Math.Min(10, names.Count); i++)
            items.Children.Add(new TextBlock("•  " + names[i]) { Key = i });
        if (names.Count > 10) items.Children.Add(T(Texts.WorkshopUpdatesMoreMessage.FormatNoThrow(names.Count), "fa-tool-muted"));
        var later = ActionButton(Texts.Later, Escape);
        later.Ref = _later;
        return WindowBody(ToolWindowHeader(Icons.Download, Texts.WorkshopUpdatesAvailable, status: names.Count.ToString()), items,
            Box("fa-tool-footer", ActionButton(Texts.UpdateAll, () => close(WorkshopUpdatePromptReply.UpdateAll), primary: true),
                ActionButton(Texts.IgnoreThisVersion, () => close(WorkshopUpdatePromptReply.IgnoreThisVersion)), later));
    }
}

internal sealed partial class DownloadItemView(AppState state, IDownloadItem item) : ToolWindowContent(state)
{
    private IDisposable? _poll;
    protected override void OnMount() { base.OnMount(); Poll(); }
    private void Poll()
    {
        if (Disposed || item.Status.IsCompleted()) return;
        _poll = Root!.Clock!.Schedule(TimeSpan.FromMilliseconds(250), () => { Refresh(); Poll(); });
    }
    protected override void Cleanup() => _poll?.Dispose();
    internal static string Eta(IDownloadItem item)
    {
        double seconds = DownloadService.EstimateRemainingSeconds(item.TotalBytes, item.DownloadedBytes, item.BytesPerSecondSpeed);
        if (!double.IsFinite(seconds) || seconds <= 0 || seconds >= TimeSpan.MaxValue.TotalSeconds) return "??h:??m:??s";
        var t = TimeSpan.FromSeconds(Math.Ceiling(seconds));
        return $"{Math.Min(99, (int)t.TotalHours):D2}h:{t.Minutes:D2}m:{t.Seconds:D2}s";
    }
    protected override Node Build()
    {
        bool paused = item.Status is DownloadStatus.Paused or DownloadStatus.PreparingAndPaused;
        bool preparing = item.Status is DownloadStatus.Preparing or DownloadStatus.PreparingAndPaused;
        string total = item.TotalBytes > 0 ? ProductionText.Bytes(item.TotalBytes) +
            $" ({Math.Clamp(100.0 * item.DownloadedBytes / item.TotalBytes, 0, 100):0}%)" : "?";
        string speed = ProductionText.Bytes(item.BytesPerSecondSpeed) + "/s";
        var info = Box("fa-stack fa-grow", T(Path.GetFileName(item.FilePath), "fa-tool-clipped"),
            Box("fa-settings-row", T($"{ProductionText.Bytes(item.DownloadedBytes)}/{total}"), T(Eta(item)), T(speed)),
            preparing ? T(Texts.PreparingMessage, "fa-tool-muted") : new C.ProgressBar
            {
                Maximum = Math.Max(1, item.TotalBytes), Value = item.DownloadedBytes,
                IsIndeterminate = State.Animations && !paused && item.TotalBytes <= 0
            });
        var line = Box("fa-inline fa-grow", info);
        if (!item.Status.IsCompleted())
        {
            var action = paused ? Texts.Resume : Texts.Pause;
            line.Children.Add(Tip(action, ActionButton(action, () =>
            {
                if (paused) item.Resume(); else item.Pause();
                Refresh();
            }, content: Icons.Make(paused ? Icons.Play : Icons.Pause, 16))));
            line.Children.Add(Tip(Texts.Cancel, ActionButton(Texts.Cancel, () => { item.Cancel(); Refresh(); }, content: Icons.Make(Icons.Dismiss, 16))));
        }
        return line;
    }
}

internal sealed partial class DownloadItemListWindow(LibrarySession session, AppState state) : ToolWindowContent(state)
{
    private IDisposable? _timer;
    private IDownloadItem[] _items = [];
    private readonly HashSet<IDownloadItem> _selected = [];
    private Point? _menu;
    private readonly Ref<Element> _firstCommand = new();
    private Func<object?, Node>? _render;
    protected override void OnMount()
    {
        base.OnMount();
        _library.NewDownloadItem += Added;
        UpdateList();
        Poll();
    }
    private readonly AddonRoot _library = session.Library;
    private void Added(IDownloadItem item) => Post(UpdateList);
    private void Poll()
    {
        if (Disposed) return;
        _timer = Root!.Clock!.Schedule(TimeSpan.FromMilliseconds(500), () => { UpdateList(); Poll(); });
    }
    private void UpdateList()
    {
        var current = session.ActiveDownloads();
        if (_items.SequenceEqual(current)) return;
        _items = current;
        _selected.IntersectWith(current);
        if (_selected.Count == 0) _menu = null;
        Refresh();
    }
    private void Apply(Action<IDownloadItem> command)
    {
        _menu = null;
        foreach (var item in _selected.ToArray()) if (!item.Status.IsCompleted()) command(item);
        UpdateList();
        Refresh();
    }
    private Node RenderItem(object? value)
    {
        var item = (IDownloadItem)value!;
        var row = Box("fa-tool-row", new C.CheckBox
        {
            AriaLabel = Path.GetFileName(item.FilePath), IsChecked = _selected.Contains(item),
            IsCheckedChanged = check => { if (check == true) _selected.Add(item); else _selected.Remove(item); Refresh(); }
        }, new DownloadItemView(State, item) { Key = item });
        row.OnPointerDown = e =>
        {
            if (e.Button != PointerButtons.Right) return;
            e.StopPropagation();
            if (!_selected.Contains(item)) { _selected.Clear(); _selected.Add(item); }
            _menu = e.Position;
            Refresh();
            Root!.RequestAfterLayout(() => _firstCommand.Current?.Focus());
        };
        return row;
    }
    private Node Commands(Point at)
    {
        var bounds = MainAppShell.Place(new Rect(at, default), new Size(180, 160), Root!.ViewportSize);
        Div Entry(string name, Node icon, Action<IDownloadItem> command)
        {
            var button = ActionButton(name, () => Apply(command), content: Box("fa-menu-entry-left", icon, T(name)));
            button.Class = "fa-menu-entry";
            button.Role = Role.MenuItem;
            return button;
        }
        var pause = Entry(Texts.Pause, Icons.Make(Icons.Pause, 16), i => i.Pause());
        pause.Ref = _firstCommand;
        var entries = Box("fa-menu-content", pause, Entry(Texts.Resume, Icons.Make(Icons.Play, 16), i => i.Resume()),
            Entry(Texts.Cancel, Icons.Make(Icons.Dismiss, 16), i => i.Cancel()));
        return new Div
        {
            Class = "fa-context-menu", Role = Role.Menu,
            Style = FormattableString.Invariant($"left:{bounds.X}px;top:{bounds.Y}px;width:{bounds.Width}px;"),
            Children = { new DismissableLayer
            {
                Active = true, OnDismiss = _ => { _menu = null; Refresh(); }, Children = new NodeList([entries])
            } }
        };
    }
    protected override void Escape()
    {
        if (_menu == null) base.Escape();
        else { _menu = null; Refresh(); }
    }
    protected override Node Build()
    {
        var body = WindowBody(ToolWindowHeader(Icons.Download, Texts.DownloadList, Texts.ToolHelpDownloadList, _items.Length.ToString()));
        if (_items.Length == 0) body.Children.Add(Box("fa-inspector-empty", Icons.Make(Icons.Download, 36), T(Texts.ToolEmptyDownloadList)));
        else body.Children.Add(new C.ItemsRepeater
        {
            Class = "fa-tool-scroll fa-tool-list", ItemsSource = _items, ItemHeight = 94, ItemKey = static i => i!,
            ItemTemplate = _render ??= RenderItem
        });
        if (_menu is { } at) body.Children.Add(Commands(at));
        else if (_selected.Count > 0) body.Children.Add(Box("fa-tool-footer",
            ActionButton(Texts.Pause, () => Apply(i => i.Pause())), ActionButton(Texts.Resume, () => Apply(i => i.Resume())),
            ActionButton(Texts.Cancel, () => Apply(i => i.Cancel()))));
        return body;
    }
    protected override void Cleanup()
    {
        _timer?.Dispose();
        _library.NewDownloadItem -= Added;
        _selected.Clear();
    }
}

internal sealed partial class IgnoredWorkshopUpdatesWindow(LibrarySession session, AppState state,
    ThumbnailCacheService thumbs, Action<AddonNode> locate, Func<string, string, Task<bool>> confirm,
    Action<WorkshopVpkAddon> update) : ToolWindowContent(state)
{
    internal sealed class RowViewModel
    {
        internal RowViewModel(WorkshopVpkAddon addon)
        {
            Addon = addon;
            Name = addon.Name;
            // Second row line, composed as one string so the window can
            // ellipsize it as a whole: group path, ignored version (to
            // the minute; seconds only added width), labeled id.
            string groupPathText = addon.Group?.NodePath ?? Texts.RootGroup;
            string ignoredVersionTimeText = addon.IgnoredUpdateTimeUpdated is { } ignored
                ? Texts.IgnoredVersionTimeFormat.FormatNoThrow(
                    DateTimeOffset.FromUnixTimeSeconds((long)ignored).LocalDateTime
                        .ToString("yyyy-MM-dd HH:mm"))
                : "";
            string publishedFileIdText = addon.PublishedFileId is { } publishedFileId
                ? $"ID {publishedFileId}"
                : "";
            MetadataText = string.Join(" · ",
                new[] { groupPathText, ignoredVersionTimeText, publishedFileIdText }
                    .Where(part => part.Length > 0));
            Status = WorkshopUpdatePromptPlanner.ClassifyIgnoredUpdate(addon);
            StatusText = Status switch
            {
                IgnoredWorkshopUpdateStatus.NewerVersionAvailable => Texts.IgnoredUpdateStatusNewer,
                IgnoredWorkshopUpdateStatus.IgnoredVersionPending => Texts.IgnoredUpdateStatusPending,
                IgnoredWorkshopUpdateStatus.InProgress => Texts.IgnoredUpdateStatusInProgress,
                IgnoredWorkshopUpdateStatus.Unknown => Texts.IgnoredUpdateStatusUnknown,
                _ => Texts.IgnoredUpdateStatusNoMarker,
            };
        }

        public WorkshopVpkAddon Addon { get; }

        public string Name { get; }

        public string MetadataText { get; }

        public IgnoredWorkshopUpdateStatus Status { get; }

        public string StatusText { get; }

        // Badge color selection for the window's local styles.
        public bool IsStatusNewer => Status == IgnoredWorkshopUpdateStatus.NewerVersionAvailable;

        public bool IsStatusPending => Status == IgnoredWorkshopUpdateStatus.IgnoredVersionPending;

        public bool IsStatusInProgress => Status == IgnoredWorkshopUpdateStatus.InProgress;

        public bool IsStatusUnknown => Status == IgnoredWorkshopUpdateStatus.Unknown;

        public bool IsStatusNoMarker => Status == IgnoredWorkshopUpdateStatus.NoUpdateMarker;
    }

    internal RowViewModel[] Rows { get; private set; } = [];
    internal HashSet<Guid> Selection { get; } = [];
    private Func<object?, Node>? _render;
    private int _queued;

    protected override void OnMount()
    {
        base.OnMount();
        Root!.Host!.WindowActivated += Activated;
        Reload();
    }
    private void Activated(bool active) { if (active) Reload(); }
    private void Schedule()
    {
        if (Interlocked.Exchange(ref _queued, 1) == 0) Post(Reload);
    }
    private void ProblemsChanged(object? sender, NotifyCollectionChangedEventArgs e) => Schedule();
    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(WorkshopVpkAddon.IgnoredUpdateTimeUpdated) or nameof(WorkshopVpkAddon.DownloadItem)
            or nameof(WorkshopVpkAddon.DownloadCheckTask) or nameof(AddonNode.Name) or nameof(AddonNode.IsValid)) Schedule();
    }
    private void Unsubscribe()
    {
        foreach (var row in Rows)
        {
            row.Addon.PropertyChanged -= Changed;
            ((INotifyCollectionChanged)row.Addon.Problems).CollectionChanged -= ProblemsChanged;
        }
    }
    private void Reload()
    {
        Interlocked.Exchange(ref _queued, 0);
        if (Disposed || !session.Library.IsValid) return;
        Unsubscribe();
        Rows = WorkshopUpdatePromptPlanner.GetIgnoredUpdates(session.Library.GetDescendants().OfType<WorkshopVpkAddon>())
            .Select(a => new RowViewModel(a)).ToArray();
        Selection.IntersectWith(Rows.Select(r => r.Addon.Id));
        foreach (var row in Rows)
        {
            row.Addon.PropertyChanged += Changed;
            ((INotifyCollectionChanged)row.Addon.Problems).CollectionChanged += ProblemsChanged;
        }
        Refresh();
    }
    internal async Task UnignoreAsync(bool all = false, bool download = false)
    {
        var addons = Rows.Select(r => r.Addon).Where(a => all || Selection.Contains(a.Id)).ToArray();
        if (addons.Length == 0 || all && !await confirm(Texts.CancelAllIgnores, Texts.ConfirmCancelAllIgnoresMessage.FormatNoThrow(addons.Length))) return;
        if (Disposed || !session.Library.IsValid) return;
        foreach (var addon in addons) if (addon.IsValid) addon.IgnoredUpdateTimeUpdated = null;
        session.Library.Save();
        Reload();
        if (download) foreach (var addon in addons) if (addon.IsValid) update(addon);
    }

    private Node Item(object? value)
    {
        var row = (RowViewModel)value!;
        var addon = row.Addon;
        return Box("fa-tool-row", new C.CheckBox
        {
            AriaLabel = addon.Name, IsChecked = Selection.Contains(addon.Id),
            IsCheckedChanged = check => { if (check == true) Selection.Add(addon.Id); else Selection.Remove(addon.Id); Refresh(); }
        }, LocateButton(addon, thumbs, locate, session.IsSandbox), Box("fa-stack fa-grow",
            Tip(row.Name, T(row.Name, "fa-tool-clipped")), Tip(row.MetadataText, T(row.MetadataText, "fa-tool-clipped fa-tool-muted"))),
            T(row.StatusText, row.IsStatusNewer ? "fa-tool-warning" : row.IsStatusUnknown ? "fa-tool-error" :
                row.IsStatusNoMarker ? "fa-tool-ok" : row.IsStatusPending ? "fa-tool-badge" : "fa-tool-muted"));
    }

    protected override Node Build()
    {
        var single = Selection.Count == 1 ? Rows.FirstOrDefault(r => Selection.Contains(r.Addon.Id))?.Addon : null;
        var tools = Box("fa-settings-card", ActionButton(Texts.UpdateNow, () => Run(() => UnignoreAsync(download: true)), Selection.Count > 0),
            ActionButton(Texts.CancelIgnore, () => Run(() => UnignoreAsync()), Selection.Count > 0),
            ActionButton(Texts.CancelAllIgnores, () => Run(() => UnignoreAsync(all: true)), Rows.Length > 0),
            Box("fa-settings-divider"), ActionButton(Texts.LocateAddon, () => locate(single!), single != null),
            ActionButton(Texts.OpenWorkshopPage, () => OpenPage(single!.PublishedFileId!.Value), single?.PublishedFileId != null));
        return WindowBody(ToolWindowHeader(Icons.Ignore, Texts.IgnoredWorkshopUpdates, Texts.ToolHelpIgnoredWorkshopUpdates,
            action: ActionButton(Texts.Refresh, Reload)), Box("fa-tool-split",
            Rows.Length == 0 ? Box("fa-inspector-empty fa-grow", Icons.Make(Icons.Ignore, 36), T(Texts.IgnoredWorkshopUpdatesEmptyHint)) :
            new C.ItemsRepeater { Class = "fa-tool-scroll fa-tool-list", ItemsSource = Rows, ItemHeight = 68,
                ItemKey = static r => ((RowViewModel)r!).Addon.Id, ItemTemplate = _render ??= Item }, tools));
    }
    protected override void Cleanup()
    {
        if (Root?.Host is { } host) host.WindowActivated -= Activated;
        Unsubscribe();
    }
}
