using AwAUI;
using AwAUI.UI;
using AwAUI.Platform;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Services;
using FireAxe.Resources;

namespace FireAxe.AwAUIApp.Views;

internal sealed partial class MainAppShell
{
    private readonly SaveManager _saves = new();
    private bool _leaving;
    internal bool CanClose { get; private set; }
    internal bool IsSandbox => _session.IsSandbox;

    private void BindLibrary()
    {
        _closed = _session.Root == null;
        _saves.Bind(_session.Settings, _session.Root);
        _sort = _session.Settings.AddonNodeSortMethod;
        _ascending = _session.Settings.IsAddonNodeAscendingOrder;
        if (HostWindow != null) HostWindow.Title = _session.Title;
        if (!_closed)
        {
            AttachPlan();
            ResetFilters();
            if (_session.Online) Post(TriggerRootCheck);
        }
        Invalidate();
    }

    private void UnbindLibrary()
    {
        _closed = true;
        DismissMenu();
        _autoPush.Attach(null, null, false, _state.AutoPushDelay);
        StopWatchingPlan();
        if (_session.Root != null) _toolWindows.CloseForRoot(_session.Root);
        _searchTimer?.Dispose();
        _searchCts?.Cancel();
        _movingNodes.Clear();
        _autoRedownloadBackoff.Clear();
        _ticksToBackup = 0;
        _currentGroup = null;
        _visible = [];
        Inspect(null);
        Viewport.SetItems([], true);
        _notices?.Dispose();
        StartNotices();
    }

    internal Task<SaveFailureChoice> SaveFailed(ISaveable item, Exception error)
    {
        var message = item is AppSettings ? Texts.SettingsSaveFailed : Texts.DirectorySaveFailed;
        return _toolWindows.ShowDialogAsync<SaveFailureChoice>(new("save-error", Texts.Error, 520, 160, 320, 120, CompactDialog: true),
            close => new FireAxeDialogContent(_state, Texts.Error, message + "\n\n" + error.Message,
                FireAxeDialogSemantic.Error, retry => close(retry ? SaveFailureChoice.Retry : SaveFailureChoice.Cancel),
                proceed: Texts.Retry, dismiss: Texts.Cancel, discard: () => close(SaveFailureChoice.Discard)), _lifetime.Token);
    }

    // Keep both queues blocked until the old root has been detached, including while retrying a save.
    private async Task<bool> PrepareToLeaveAsync(Func<Task<bool>> commit)
    {
        if (_disposed || _leaving || CanClose) return false;
        _leaving = true;
        _autoPush.Leave();
        var root = _session.Root;
        var imports = _session.CurrentImports;
        using var blockImports = imports?.BlockNew();
        using var blockDeletion = root?.Deletions.BlockNew();
        try
        {
            if (imports != null)
            {
                await imports.DrainAsync();
                // Wait for the import dialog to finish applying the result and close, too.
                await _importGate.WaitAsync();
                _importGate.Release();
            }
            await _deployments.Running;
            if (root != null && !await root.Deletions.DrainAsync()) return false;
            if (_disposed || !await _saves.PrepareToLeaveAsync(SaveFailed) || _disposed) return false;
            return await commit();
        }
        catch (OperationCanceledException) when (_disposed) { return false; }
        catch (Exception ex) { Error(ex); return false; }
        finally
        {
            _leaving = false;
            if (!_disposed && !CanClose && root == _session.Root) _autoPush.LeaveCancelled();
        }
    }

    internal async Task<bool> OpenDirectoryAsync(string dirPath)
    {
        if (_disposed || _leaving) return false;
        try
        {
            var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dirPath));
            var version = IsSandbox ? null : LibrarySession.CheckDirectory(path);
            if (version != null && !await Confirm(Texts.ConfirmOpenHigherVersionFileMessage,
                $"{path} ({version})\n{Texts.ConfirmOpenHigherVersionFileDetail}")) return false;
            return await PrepareToLeaveAsync(async () =>
            {
                var session = _session;
                var previous = session.Root;
                // A failed load leaves the existing library and its tool windows intact.
                var sibling = IsSandbox ? session.OpenSibling(path) : null;
                var next = sibling?.Library ?? session.LoadRoot(path, version != null);
                UnbindLibrary();
                if (sibling != null)
                {
                    ClearUpdate();
                    _session = sibling;
                    _state.Load(sibling.Settings, _state.Dark);
                    session.Dispose();
                }
                else
                {
                    session.SetRoot(next);
                    session.Settings.LastOpenDirectory = path;
                    session.Settings.TrySave();
                }
                BindLibrary();
                if (sibling == null && previous != null) await previous.DisposeAsync();
                return true;
            });
        }
        catch (Exception ex) { Error(ex); return false; }
    }

    internal Task<bool> CloseLibraryAsync() => PrepareToLeaveAsync(async () =>
    {
        var root = _session.Root;
        if (root == null) return false;
        UnbindLibrary();
        _session.SetRoot(null);
        _session.Settings.LastOpenDirectory = null;
        _session.Settings.TrySave();
        BindLibrary();
        await root.DisposeAsync();
        return true;
    });

    internal Task<bool> CloseWindowAsync(Window window, Func<bool>? beforeClose = null) =>
        PrepareToLeaveAsync(async () =>
        {
            if (beforeClose != null && !beforeClose()) return false;
            CanClose = true;
            _saves.Dispose();
            if (_session.Root is { } root)
            {
                UnbindLibrary();
                _session.SetRoot(null);
                await root.DisposeAsync();
            }
            window.Close();
            return true;
        });
}
