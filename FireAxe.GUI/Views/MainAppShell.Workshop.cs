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
    private CancellationTokenSource? _detailsQuery;
    private PublishedFileDetails? _publishedDetails;

    private void RefreshWorkshopDetails(WorkshopVpkAddon? node)
    {
        _detailsQuery?.Cancel();
        _detailsQuery?.Dispose();
        _detailsQuery = null;
        _publishedDetails = null;
        if (node is not { IsValid: true, IsNonVpkArchiveOnly: false, PublishedFileId: not null }) return;
        _publishedDetails = node.PublishedFileDetailsCache;
        if (_publishedDetails != null) return;
        _detailsQuery = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _ = LoadDetails(node, _detailsQuery.Token);
    }

    private async Task LoadDetails(WorkshopVpkAddon node, CancellationToken token)
    {
        try
        {
            var details = await node.GetPublishedFileDetailsAllowCacheAsync(token);
            Post(() =>
            {
                if (token.IsCancellationRequested || node != _inspected || !node.IsValid) return;
                _publishedDetails = details;
                Invalidate();
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { Post(() => { if (!token.IsCancellationRequested) Error(error); }); }
    }

    private void WorkshopSection(Div panel, WorkshopVpkAddon w)
    {
        bool canSave = w.CanSaveRawArchive();
        string save = w.NonVpkArchiveFormat is { Length: > 0 } format
            ? Texts.SaveAsArchiveFormat.FormatNoThrow(format) : Texts.SaveRawWorkshopFileAs;
        if (canSave)
        {
            var warning = Box("fa-archive-warning", Heading(Texts.WorkshopNonVpkArchiveSecurityWarningTitle),
                Value(Texts.WorkshopNonVpkArchiveSecurityWarningBody));
            warning.Id = "nonVpkArchiveSecurityWarningCard";
            panel.Children.Add(warning);
        }
        Node Save() => GroupAction(save, Icons.Download, () => PickArchive(w, save), canSave);
        Node Open() => GroupAction(Texts.OpenWorkshopPage, Icons.Steam,
            () => { if (w.PublishedFileId is ulong id) OpenWorkshop(id); }, w.PublishedFileId.HasValue);
        if (w.IsNonVpkArchiveOnly)
        {
            panel.Children.Add(GroupActions(Save(),
                GroupAction(Texts.ShowInFileExplorer, Icons.Folder, () => OpenInExplorer(w.FullFilePath)),
                Open(), GroupAction(Texts.RemoveFromLibrary, Icons.Delete, () => RemoveArchive(w),
                    w.SaveRawArchiveTask is not { IsCompleted: false }, danger: true)));
            return;
        }

        if (w.DownloadItem is { } download)
            panel.Children.Add(Box("fa-card", Heading(Texts.Download), new DownloadItemView(_state, download) { Key = download }));
        var card = Box("fa-card", Heading(Texts.Workshop));
        if (w.HasUnverifiedDependencies) card.Children.Add(Box("fa-warning-card", Value(w.DependenciesVerificationReason switch
        {
            WorkshopDependencyVerificationReason.VersionChanged => Texts.RequiredUnverifiedStale,
            WorkshopDependencyVerificationReason.Truncated => Texts.RequiredUnverifiedTruncated,
            _ => Texts.RequiredUnverifiedVersion
        })));
        card.Children.Add(GroupActions(Open(),
            GroupAction(Texts.ApplyTagsFromWorkshop, Icons.Tag, () => { w.RequestApplyTagsFromWorkshop = true; CheckNode(w); }, w.PublishedFileId.HasValue),
            GroupAction(Texts.CheckRequiredItems, Icons.DependencySearch,
                () => { if (w.PublishedFileId is ulong id) ReviewWorkshop(w, id, false); }, w.PublishedFileId.HasValue),
            w.CanRequestUpdate() || w.DownloadItem != null ? GroupAction(Texts.DownloadUpdateNow, Icons.Download, () => UpdateWorkshop(w)) : null,
            canSave ? Save() : null,
            GroupAction(Texts.DeleteRedundantVpkFiles, Icons.Delete, () => CleanRedundant(true, w)),
            GroupAction(Texts.ConvertToLocalAddon, Icons.Drive, () => ConvertLocal([w]))));
        card.Children.Add(Pair(Texts.ItemId, Inline(Texts.ItemId, w.PublishedFileId?.ToString() ?? "", value =>
        {
            if (!WorkshopInput.TryParse(value.Trim(), out ulong id)) throw new ArgumentException(Texts.InvalidPublishedFileIdMessage);
            ReviewWorkshop(w, id, true);
        })));
        card.Children.Add(Pair(Texts.AutoUpdateStrategy, new C.CheckBox
        {
            AriaLabel = Texts.AutoUpdateStrategy, IsThreeState = true, IsChecked = w.IsAutoUpdate,
            IsCheckedChanged = value => Edit(() => w.IsAutoUpdate = value)
        }));
        panel.Children.Add(card);
        var d = w.PublishedFileDetailsCache ?? _publishedDetails;
        panel.Children.Add(Box("fa-card", Heading(Texts.PublishedFileDetails),
            Heading(Texts.TitleColon), Value(d?.Title), Heading(Texts.TagsColon),
            Value(string.Join(", ", d?.Tags?.OfType<PublishedFileDetails.TagObject>().Select(t => t.Tag) ?? [])),
            Heading(Texts.DescriptionColon), Value(d?.Description), Pair(Texts.ViewsColon, Value(d?.Views)),
            Pair(Texts.SubscriptionsColon, Value(d?.Subscriptions)), Pair(Texts.FavoritesColon, Value(d?.Favorited)),
            Pair(Texts.LifetimeSubscriptionsColon, Value(d?.LifetimeSubscriptions)), Pair(Texts.LifetimeFavoritesColon, Value(d?.LifetimeFavorited))));
    }

    private async void UpdateWorkshop(WorkshopVpkAddon w)
    {
        try { await w.UpdateIfNeededAsync(); if (!_disposed) Refresh(); }
        catch (Exception ex) { Error(ex); }
    }

    private async void PickArchive(WorkshopVpkAddon w, string title)
    {
        try
        {
            if (w.GetRawArchiveSaveFileName() is not { } name) return;
            if (await SaveTarget(title, name) is { } target && _inspected == w) await SaveArchive(w, target);
        }
        catch (Exception ex) { Error(ex); }
    }

    internal async Task SaveArchive(WorkshopVpkAddon w, string target)
    {
        if (_leaving || _session.Root is not { } root || !w.IsValid || w.Root != root || !w.CanSaveRawArchive() ||
            w.GetNonVpkArchiveProblem()?.FilePath is not { } file) return;
        target = CheckSaveTarget(target);
        var source = _session.IsSandbox ? SandboxProfilePaths.CheckImportPath(w.FullFilePath, file) : file;
        if (!File.Exists(source)) throw new FileNotFoundException(source);
        bool remove = w.IsNonVpkArchiveOnly;
        var result = await w.SaveRawArchiveAsync(target);
        if (_disposed || _leaving || _inspected != w || !w.IsValid || root != _session.Root) return;
        if (result.Status != DownloadStatus.Succeeded)
        {
            if (result.Exception != null) throw result.Exception;
            return;
        }
        if (remove && w.IsNonVpkArchiveOnly)
        {
            await w.DestroyWithFileAsync();
            if (_disposed || root != _session.Root) return;
            root.Save();
            Refresh();
            Notify(Texts.SaveRawWorkshopFileSucceededAndRemoved.FormatNoThrow(target));
        }
        else Notify(Texts.SaveRawWorkshopFileSucceeded.FormatNoThrow(target));
    }

    private async void RemoveArchive(WorkshopVpkAddon w)
    {
        try
        {
            if (_leaving || _session.Root is not { } root || !w.IsValid || !w.IsNonVpkArchiveOnly || w.Root != root) return;
            await w.DestroyWithFileAsync();
            if (_disposed || root != _session.Root) return;
            root.Save();
            Refresh();
        }
        catch (Exception ex) { Error(ex); }
    }

    private readonly WorkshopClipboard _clipboard = new();
    private IDisposable? _clipboardTimer;
    private bool _prompting;

    private void WatchClipboard()
    {
        if (_disposed || HostWindow == null) return;
        _clipboardTimer = Root!.Clock!.Schedule(TimeSpan.FromMilliseconds(500), async () =>
        {
            try
            {
                if (_disposed || _closed || HasDialog || HostWindow is not { IsActive: true, IsModalBlocked: false } ||
                    !_session.Settings.IsAutoDetectWorkshopItemLinkInClipboard) return;
                var root = _session.Root;
                var group = _currentGroup;
                var text = await new AwAuiClipboardService(Platform).GetTextAsync(_lifetime.Token);
                if (_disposed || _leaving || _closed || root != _session.Root || group != _currentGroup) return;
                var id = await _clipboard.CheckAsync(text, link => Confirm(Texts.WorkshopAddon,
                    Texts.AutoDetectWorkshopItemLinkDialogMessage + Environment.NewLine + link));
                if (id.HasValue && !_disposed && !_closed && !_leaving && root == _session.Root && group == _currentGroup)
                    await DiscoverAsync(id.Value, group, null, false, null, _lifetime.Token);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Error(ex); }
            finally { WatchClipboard(); }
        });
    }

    private async void NewWorkshop()
    {
        var session = _session;
        var group = _currentGroup;
        try
        {
            await _toolWindows.ShowDialogAsync<bool>(new("workshop-addon", Texts.WorkshopAddon, 480, 160, 320, 120, session.Root, CompactDialog: true),
                close => new NewWorkshopAddonWindow(_state, (id, owner, token) =>
                    DiscoverAsync(id, group, null, false, owner, token), close), _lifetime.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Error(ex); }
    }

    private async void ReviewWorkshop(WorkshopVpkAddon w, ulong id, bool assign)
    {
        try { await DiscoverAsync(id, w.Group, w, !assign, null, _lifetime.Token); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Error(ex); }
    }

    private async Task<bool> DiscoverAsync(ulong id, AddonGroup? group, WorkshopVpkAddon? target, bool recheck, Window? owner, CancellationToken token)
    {
        var session = _session;
        if (_leaving || session.Root is not { } root) return false;
        var result = await _toolWindows.ShowDialogAsync<WorkshopResult?>(new("workshop-dependencies", Texts.CheckRequiredItems,
            760, 600, 660, 450, session.Root, owner), close =>
                new WorkshopDependencyWindow(session, _state, _toolWindows, id, group, target, recheck, close), token);
        if (_disposed || _leaving || root != _session.Root || token.IsCancellationRequested) return false;
        if (result?.Collection is ulong collection) return await CollectionAsync(collection.ToString(), group, owner, token);
        if (result?.Main is not { IsValid: true } main) { Refresh(); return false; }
        if (owner == null) LocateNode(main);
        else { _currentGroup = main.Group; ResetFilters([main]); }
        return true;
    }

    private async void NewCollection()
    {
        try { await CollectionAsync("", _currentGroup, null, _lifetime.Token); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Error(ex); }
    }

    private async Task<bool> CollectionAsync(string initial, AddonGroup? parent, Window? owner, CancellationToken token)
    {
        var session = _session;
        if (_leaving || session.Root is not { } root) return false;
        var group = await _toolWindows.ShowDialogAsync<AddonGroup?>(new("workshop-collection", Texts.WorkshopCollection,
            480, 540, 420, 350, session.Root, owner), close =>
                new NewWorkshopCollectionWindow(session, _state, parent, close, initial), token);
        if (_disposed || _leaving || root != _session.Root || group == null) return false;
        _currentGroup = group.Group;
        ResetFilters([group]);
        return true;
    }

    private void OpenDownloads() => _toolWindows.OpenOrActivate(
        new("downloads", Texts.DownloadList, 700, 700, 560, 420, _session.Root), () => new DownloadItemListWindow(_session, _state));

    private void OpenIgnored() => _toolWindows.OpenOrActivate(
        new("ignored-updates", Texts.IgnoredWorkshopUpdates, 700, 700, 560, 420, _session.Root),
        () => new IgnoredWorkshopUpdatesWindow(_session, _state, _thumbs, LocateNode, Confirm, UpdateWorkshop));

    private async void PromptAfterCheck(LibrarySession session)
    {
        if (_prompting || session.Root is not { } root || !session.Settings.IsWorkshopUpdatePromptEnabled) return;
        _prompting = true;
        try
        {
            if (root.CheckTask is { } check) await check;
            if (_disposed || _closed || _session != session || root != _session.Root || !root.IsValid || !session.Settings.IsWorkshopUpdatePromptEnabled) return;
            var candidates = WorkshopUpdatePromptPlanner.GetPromptCandidates(root.GetDescendants().OfType<WorkshopVpkAddon>());
            if (candidates.Count == 0) return;
            var updates = candidates.Select(w => (Node: w, Version: w.AvailableUpdateTimeUpdated ??
                WorkshopUpdatePromptPlanner.GetUpdateAvailableProblem(w)?.TimeUpdated)).ToArray();
            var result = await _toolWindows.ShowDialogAsync<WorkshopUpdatePromptReply>(new("workshop-updates",
                Texts.WorkshopUpdatesAvailable, 560, 420, 460, 340, session.Root),
                close => new WorkshopUpdatePromptWindow(_state, candidates.Select(n => n.Name).ToArray(), close), _lifetime.Token);
            if (_disposed || _closed || _session != session || root != _session.Root || result == WorkshopUpdatePromptReply.Later) return;
            foreach (var (node, version) in updates)
            {
                if (!WorkshopUpdatePromptPlanner.IsPromptCandidate(node)) continue;
                if (result == WorkshopUpdatePromptReply.UpdateAll) UpdateWorkshop(node);
                else node.IgnoredUpdateTimeUpdated = version;
            }
            session.Root.Save();
            Refresh();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Error(ex); }
        finally { _prompting = false; }
    }
}
