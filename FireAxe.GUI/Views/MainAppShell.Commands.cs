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
    private Task<bool> Confirm(string title, string detail) =>
        new AwAuiDialogService(Platform, _toolWindows, HostWindow, _session.Root).ConfirmAsync(title, detail, true, _lifetime.Token);

    private void CloseLibrary() => _ = CloseLibraryAsync();

    private void Edit(Action change)
    {
        if (_closed || _leaving || _disposed) return;
        Guard(() =>
        {
            change();
            _session.Library.Save();
            Refresh();
        });
    }

    internal void Toggle(AddonNode node)
    {
        if (!node.IsValid || node.IsPendingDeletion || node.Root != _session.Root || node is WorkshopVpkAddon { IsNonVpkArchiveOnly: true }) return;
        Edit(() => AutoPushCoordinator.Edit(node.Root, () => { node.IsEnabled = !node.IsEnabled; }, "toggle"));
    }

    private void SetEnabled(bool enabled) => Edit(() => AutoPushCoordinator.Edit(_session.Library, () =>
    {
        foreach (var node in Selected.ToArray()) node.IsEnabled = enabled;
    }));

    internal void Recursive(bool enabled, bool groupsOnly)
    {
        if (_session.Root is not { } root || _leaving) return;
        Guard(() =>
        {
            var change = AutoPushCoordinator.Edit(root, () => RecursiveEnableChange.Apply(root, Selected, enabled, groupsOnly));
            string message = change.ChangedCount == 0 ? Texts.RecursiveUnchanged :
                (enabled ? Texts.RecursiveEnabled : Texts.RecursiveDisabled).FormatNoThrow(change.ChangedCount);
            if (change.ProtectedGroups) message += " " + Texts.RecursiveProtected;
            if (change.ChangedCount > 0) { root.Save(); Refresh(); }
            _notices?.Show(message, change.ChangedCount == 0 ? null : Undo, Fallback);

            void Undo()
            {
                if (root != _session.Root || !root.IsValid) return;
                int restored = AutoPushCoordinator.Edit(root, change.Undo, "undo-recursive");
                if (restored > 0) { root.Save(); Refresh(); }
                Notify(restored == change.ChangedCount ? Texts.RecursiveRestored.FormatNoThrow(restored)
                    : Texts.RecursivePartialUndo.FormatNoThrow(restored, change.ChangedCount - restored),
                    restored == change.ChangedCount ? NoticeKind.Success : NoticeKind.Warning);
            }
        });
    }

    private void StartMove()
    {
        foreach (var node in Selected)
            if (node.IsValid && !node.IsPendingDeletion && !_movingNodes.Contains(node)) _movingNodes.Add(node);
        Invalidate();
    }

    private void MoveNodesHere(IEnumerable<AddonNode> nodes)
    {
        foreach (var n in nodes.ToArray())
        {
            if (!n.IsValid || n.IsPendingDeletion) { _movingNodes.Remove(n); continue; }
            Guard(() =>
            {
                if (!n.IsValidMove(_currentGroup)) throw new InvalidOperationException(Texts.AddonNodeInvalidMoveMessage);
                n.MoveTo(_currentGroup);
                _movingNodes.Remove(n);
            });
        }
        Guard(_session.Library.Save);
        Refresh();
    }

    private void CancelMove() { _movingNodes.Clear(); Invalidate(); }
    private static readonly Func<object?, object> NodeKey = item => ((AddonNode)item!).Id;
    private Func<object?, Node>? _movingTemplate;
    private Node MovingChip(object? item)
    {
        var n = (AddonNode)item!;
        var row = Box("fa-moving-chip", ActionButton(n.Name, () => LocateNode(n)),
            Button("fa-icon-btn", Texts.MoveHere, () => MoveNodesHere([n]), Icons.Make(Icons.Checkmark, 16)),
            Button("fa-icon-btn", Texts.Remove, () => { _movingNodes.Remove(n); Invalidate(); }, Icons.Make(Icons.Dismiss, 16)));
        row.Key = n.Id;
        return row;
    }

    private Div MovingBar()
    {
        _movingNodes.RemoveAll(n => !n.IsValid || n.IsPendingDeletion);
        var chips = Box("fa-moving-chips");
        if (_movingNodes.Count > 100) chips.Children.Add(new C.ItemsRepeater
        {
            Class = "fa-moving-repeater", ItemsSource = _movingNodes.ToArray(), ItemHeight = 44,
            ItemTemplate = _movingTemplate ??= MovingChip, ItemKey = NodeKey
        });
        else foreach (var node in _movingNodes) chips.Children.Add(MovingChip(node));
        return Box("fa-moving-bar", new TextBlock(Texts.MovingColon), chips,
            ActionButton(Texts.MoveHere, () => MoveNodesHere(_movingNodes)), ActionButton(Texts.Cancel, CancelMove));
    }

    private void NewNode<T>() where T : AddonNode => Guard(() =>
    {
        var node = AddonNode.Create<T>(_session.Library, _currentGroup);
        node.Name = node.Parent.GetUniqueChildName(node switch
        {
            AddonGroup => Texts.UnnamedGroup, RefAddonNode => Texts.UnnamedReferenceAddon, _ => Texts.UnnamedWorkshopAddon
        });
        if (node is AddonGroup) Directory.CreateDirectory(node.FullFilePath);
        if (node is WorkshopVpkAddon w) w.RequestAutoSetName = true;
        _session.Library.Save();
        ResetFilters([node]);
    });

    private void CreateRefs() => Guard(() =>
    {
        using var hold = _session.Library.BlockAutoCheck();
        var refs = RefAddonNode.CreateBasedOn(Selected.ToArray(), _currentGroup).ToArray();
        foreach (var item in refs) item.CheckSelfAndDescendants();
        _session.Library.Save();
        ResetFilters(refs);
    });

    private IEnumerable<AddonNode> Targets(bool selected) => selected ?
        Selected.SelectMany(n => n.GetSelfAndDescendants()).Distinct() : _session.Library.GetDescendants();

    internal void ClearCaches() => Edit(() =>
    {
        var root = _session.Library;
        var active = new HashSet<ulong>();
        foreach (var node in root.GetDescendants())
        {
            if (!node.IsValid) continue;
            node.ClearCaches();
            ulong? id = node switch
            {
                WorkshopVpkAddon workshop => workshop.PublishedFileId,
                LocalVpkAddon local => local.FormerPublishedFileId,
                _ => null
            };
            if (id is > 0) active.Add(id.Value);
        }
        _thumbs.Clear();
        if (!Directory.Exists(root.CacheDirectoryPath)) return;
        var cache = _session.CheckLibraryFile(root.CacheDirectoryPath);
        PreviewFiles.PruneOrphanOriginals(cache, active);
        var thumbnails = Path.Join(cache, "thumbs");
        if (Directory.Exists(thumbnails)) Directory.Delete(_session.CheckLibraryFile(thumbnails), recursive: true);
    });

    private void Randomize(bool selected) => Edit(() =>
    {
        int count = AutoPushCoordinator.Edit(_session.Library,
            () => Targets(selected).OfType<AddonGroup>().Count(g => g.EnableOneChildRandomlyIfSingleRandom()));
        Notify(count == 0 ? Texts.NoItemRandomSelected : Texts.ItemsRandomSelectedWithCount.FormatNoThrow(count),
            count == 0 ? NoticeKind.Info : NoticeKind.Success);
    });

    private async void CleanRedundant(bool selected, WorkshopVpkAddon? single = null)
    {
        try
        {
            if (_session.Root is not { } root || _leaving) return;
            IEnumerable<WorkshopVpkAddon> items = single != null ? [single] : Targets(selected).OfType<WorkshopVpkAddon>();
            var report = WorkshopVpkAddon.DeleteRedundantVpkFilesReport.Combine(items.Select(n => n.RequestDeleteRedundantVpkFiles()));
            if (report.Files.Count == 0) { Notify(Texts.WorkshopVpkAddonDeleteRedundantVpkFilesReportEmptyMessage, NoticeKind.Info); return; }
            string size = ProductionText.Bytes(report.TotalFileSize);
            if (!await Confirm(Texts.DeleteRedundantVpkFiles,
                Texts.WorkshopVpkAddonDeleteRedundantVpkFilesReportConfirmMessage.FormatNoThrow(report.Files.Count, size))
                || root != _session.Root || _disposed) return;
            report.Execute();
            Notify(Texts.WorkshopVpkAddonDeleteRedundantVpkFilesReportSuccessMessage.FormatNoThrow(report.Files.Count, size));
        }
        catch (Exception ex) { Error(ex); }
    }

    private async void CleanMissing(bool selected)
    {
        try
        {
            var items = Targets(selected).Where(n => n.RequireFile && !n.IsPendingDeletion && !FileSystemUtils.Exists(n.FullFilePath)).ToArray();
            if (items.Length == 0) { Notify(Texts.AddonsWithMissingFilesNotFound, NoticeKind.Info); return; }
            if (await Confirm(Texts.DeleteAddonsWithMissingFiles, Texts.ConfirmDeleteAddonsWithMissingFilesWithCount.FormatNoThrow(items.Length)))
                await QueueDeletion(items, DeletionMode.Missing);
        }
        catch (Exception ex) { Error(ex); }
    }

    private async void DeleteNodes(IEnumerable<AddonNode> nodes, bool permanent)
    {
        try
        {
            var items = nodes.ToArray();
            if (items.Length == 0) return;
            int extra = items.OfType<AddonGroup>().SelectMany(g => g.GetDescendants()).Except(items).Count();
            string message = permanent
                ? extra > 0 ? Texts.ConfirmPermanentDeleteWithDescendants : Texts.ConfirmPermanentDeleteMessage
                : extra > 0 ? Texts.ConfirmDeleteWithDescendants : Texts.ConfirmDeleteMessage;
            if (await Confirm(permanent ? Texts.ConfirmPermanentDelete : Texts.ConfirmDelete,
                message.FormatNoThrow(items.Length, items[0].Name, extra)))
                await QueueDeletion(items, permanent ? DeletionMode.Permanent : DeletionMode.Recycle);
        }
        catch (Exception error) { Error(error); }
    }

    internal async Task QueueDeletion(AddonNode[] nodes, DeletionMode mode)
    {
        if (_disposed || _leaving || nodes.Length == 0 || nodes.Any(n => !n.IsValid || n.Root != _session.Root)) return;
        if (_session.Root is not { } root) return;
        var batch = root.Deletions.Begin(nodes, mode);
        if (batch == null) { Notify(Texts.DeletionUnavailable, NoticeKind.Warning); return; }
        Refresh();
        if (batch.SupportsUndo)
        {
            string label = mode == DeletionMode.Missing ? Texts.PendingDeletion.FormatNoThrow(batch.Count, batch.FirstName)
                : batch.Count == 1 ? Texts.PendingPermanentItem.FormatNoThrow(batch.FirstName)
                : Texts.PendingPermanentDeletion.FormatNoThrow(batch.Count, batch.FirstName);
            _notices!.Show(label, () => batch.Undo(), Fallback,
                mode == DeletionMode.Permanent ? NoticeKind.Warning : NoticeKind.Success, onExpire: batch.Commit);
        }
        // Keep the undo notice reachable until the queue commits. Core owns all IO after that point.
        ProgressDialog? progress = null;
        if (batch.Count > 1)
        {
            await batch.Decision;
            if (!_disposed && _session.Root == root && root.IsValid && !batch.Completion.IsCompleted)
                progress = new ProgressDialog(Tools, Texts.Deleting, null, _lifetime.Token);
        }
        AddonDeletionQueue.Result result;
        try { result = await batch.Completion; }
        finally { if (progress != null) await progress.CloseAsync(); }
        if (_disposed || _session.Root != root) return;
        root.Save();
        Refresh(select: result.Undone ? nodes : null);
        if (result.Undone) Notify(Texts.DeletionCancelled, NoticeKind.Info);
        else if (result.Failures.Count > 0) Error(result.Failures[0].Error);
        else if (result.Skipped > 0) Notify(Texts.DeletionChanged.FormatNoThrow(result.Skipped), NoticeKind.Warning);
    }

}
