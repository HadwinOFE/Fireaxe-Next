using AwAUI;
using AwAUI.UI;
using AwAUI.Platform;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Services;
using FireAxe.Resources;
using FireAxe.Views;
using FireAxe.ViewModels;
using C = AwAUI.Controls;
using Icons = FireAxe.AwAUIApp.Theme.FireAxeIcons;

namespace FireAxe.AwAUIApp.Views;

internal sealed partial class AppUpdateWindow(AppState state, AppUpdateViewModel model, Action ignore,
    Func<Action, Task> apply, Action closed) : ToolWindowContent(state)
{
    protected override void OnMount()
    {
        base.OnMount();
        model.Changed += Changed;
    }
    private void Changed() => Post(Refresh);

    private sealed record Paragraph(int Index, ReleaseNoteEntry Entry);
    private bool? _english;
    private Paragraph[] _entries = [];
    private ToolList<Paragraph>? _list;

    private static Div ParagraphView(Paragraph paragraph)
    {
        var entry = paragraph.Entry;
        var text = Box("fa-stack fa-grow");
        if (!string.IsNullOrEmpty(entry.Title)) text.Children.Add(T(entry.Title, "fa-section-title fa-selectable"));
        if (entry.Body.Length > 0) text.Children.Add(T(entry.Body, "fa-selectable"));
        var line = entry.IsBullet ? Box("fa-inline", T("•"), text) : text;
        line.Key = paragraph.Index;
        return line;
    }

    private Node ReleaseNotes()
    {
        if (_english != State.English)
        {
            _english = State.English;
            _entries = model.Notes(State.English).Select((entry, i) => new Paragraph(i, entry)).ToArray();
        }
        if (_entries.Length > 100)
            return (_list ??= new(p => p.Index, p => Box("fa-stack fa-tool-scroll", ParagraphView(p)), 120)).View(_entries);
        return Box("fa-stack fa-tool-scroll", _entries.Select(ParagraphView).ToArray());
    }
    protected override void Cleanup()
    {
        model.Changed -= Changed;
        closed();
    }
    protected override void Accept() => Escape();
    protected override void Escape() { if (!model.Installing) base.Escape(); }

    protected override Node Build()
    {
        var body = WindowBody(ToolWindowHeader(Icons.Download, Texts.AppUpdateAvailable, status: model.VersionChange),
            T(Texts.ReleaseNotes, "fa-section-title"), ReleaseNotes());
        if (model.Error != null) body.Children.Add(T(model.Error, "fa-tool-error fa-selectable"));
        if (model.RequiresConfirmation)
        {
            body.Children.Add(T(model.Mirror == null ? Texts.UpdateNoMirror :
                Texts.UpdateMirrorWarning.FormatNoThrow(new Uri(model.Mirror).Authority), "fa-tool-warning"));
            if (model.Mirror != null) body.Children.Add(ActionButton(Texts.ConfirmMirrorIntegrity, () => Run(() => model.DownloadAsync(true))));
        }
        else if (model.IsDownloading)
            body.Children.Add(Box("fa-inline", Box("fa-stack fa-grow",
                new C.ProgressBar { Maximum = 100, Value = model.Percent, IsIndeterminate = State.Animations && model.Indeterminate },
                T(model.ProgressText, "fa-tool-muted")), ActionButton(Texts.Cancel, model.Cancel)));
        else if (model.IsReady)
            body.Children.Add(ActionButton(Texts.RestartAndUpdate, () => Run(() => model.InstallAsync(apply)), !model.Installing, true));
        else body.Children.Add(ActionButton(Texts.DownloadAndUpdate, () => Run(() => model.DownloadAsync()), model.CanDownload, true));
        body.Children.Add(Box("fa-tool-footer", ActionButton(Texts.GoToReleasePage,
            () => Run(() => new AwAuiLauncherService(Platform).LaunchUriAsync(new Uri(model.ReleaseUrl), Lifetime)),
            !model.Installing, !model.CanDownload),
            ActionButton(Texts.IgnoreThisVersion, () => { ignore(); Escape(); }, model.CanIgnore),
            ActionButton(Texts.Later, Escape, !model.Installing)));
        return body;
    }
}

internal sealed partial class MainAppShell
{
    private AppUpdateSession? _checker;
    private AppUpdateViewModel? _update;
    private NoticeService.Notice? _background;
    private bool _checking, _updateVisible;

    private Node? UpdateHeader()
    {
        if (_checking)
        {
            var cancel = Button("fa-update-cancel", Texts.CancelUpdateCheck, () => _checker?.Cancel(), new TextBlock(Texts.Cancel));
            return Box("fa-update-pill", Box("fa-spinner"),
                new TextBlock(Texts.CheckingForUpdatesMessage) { Class = "fa-update-label" },
                Tip(Texts.CancelUpdateCheck, cancel));
        }
        if (_updateVisible || _update is not { } model) return null;
        string action = model.IsReady ? Texts.RestartAndUpdate : Texts.ViewUpdate;
        string label = model.IsDownloading && !model.Indeterminate ? $"{model.Percent:0}%" : action;
        return Button("fa-update-pill fa-update-link", action, ShowUpdate, Icons.Make(Icons.Download, 15),
            new TextBlock(label) { Class = "fa-update-label" });
    }

    private void CheckUpdates() => _ = CheckUpdatesAsync(false);

    internal async Task CheckUpdatesAsync(bool silent, Func<CancellationToken, Task<AppUpdateCheckResult>>? check = null)
    {
        if (_disposed) return;
        if (_update != null) { if (!silent) ShowUpdate(); return; }
        var session = _session;
        try
        {
            _checker ??= new AppUpdateSession(visible =>
            {
                _checking = visible;
                if (!_disposed) Invalidate();
            });
            using var lease = session.Settings.Routes.Acquire();
            var outcome = await _checker.CheckAsync(silent, check ?? (token => AppUpdateViewModel.CheckAsync(session, token)), lease.GenerationId);
            if (_disposed || outcome == null || session != _session) return;
            var (result, quiet) = outcome.Value;
            if (result.Status == AppUpdateCheckStatus.UpToDate)
            {
                if (!quiet) Notify(Texts.CurrentVersionLatestMessage, NoticeKind.Info);
                return;
            }
            if (result.Status == AppUpdateCheckStatus.Failed)
            {
                if (quiet) return;
                var message = result.Failure switch
                {
                    AppUpdateFailure.RateLimited => Texts.UpdateCheckRateLimited,
                    AppUpdateFailure.Timeout => Texts.UpdateCheckTimeout,
                    AppUpdateFailure.Http => Texts.UpdateCheckHttpError.FormatNoThrow((int?)result.ResponseStatus),
                    AppUpdateFailure.InvalidResponse => Texts.UpdateCheckInvalidResponse,
                    AppUpdateFailure.Unexpected => Texts.UpdateCheckUnexpected,
                    _ => Texts.FailedToGetLatestVersion
                };
                if (await _toolWindows.ShowDialogAsync<bool>(new("update-error", Texts.FailedToGetLatestVersion, 520, 160, 320, 120, CompactDialog: true),
                    close => new FireAxeDialogContent(_state, Texts.FailedToGetLatestVersion, message, FireAxeDialogSemantic.Error,
                        close, proceed: Texts.OpenReleasesPage, dismiss: Texts.Close), _lifetime.Token))
                    await new AwAuiLauncherService(Platform).LaunchUriAsync(new Uri(AppUpdateViewModel.Repository + "/releases"), _lifetime.Token);
                return;
            }
            if (quiet && AppUpdateChecker.IsVersionSuppressed(result.LatestTagName, session.Settings.SuppressedUpdateRequestVersion)) return;
            OpenUpdate(new(session, result));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!silent) Error(ex); }
    }

    internal void OpenUpdate(AppUpdateViewModel model)
    {
        _update = model;
        model.Changed += UpdateChanged;
        ShowUpdate();
    }

    private void ShowUpdate()
    {
        if (_update is not { } model || _disposed) return;
        _background?.Dismiss();
        _background = null;
        _updateVisible = true;
        Invalidate();
        bool ignored = false;
        _toolWindows.OpenOrActivate(new("app-update", Texts.Update, 600, 480, 480, 420, _session.Root),
            () => new AppUpdateWindow(_state, model, () => Guard(() =>
            {
                _session.Settings.SuppressedUpdateRequestVersion = model.Tag;
                _session.Settings.Save();
                ignored = true;
            }), ApplyUpdateAsync, () =>
            {
                if (model != _update || _disposed) return;
                _updateVisible = false;
                // A transfer can finish with an error or a confirmation prompt while the window is open.
                if (ignored) ClearUpdate();
                else UpdateChanged();
            }));
    }

    private async Task ApplyUpdateAsync(Action launch)
    {
        if (HostWindow is { } owner)
            await CloseWindowAsync(owner, () => { launch(); return true; });
    }

    private void UpdateChanged() => Post(() =>
    {
        if (_updateVisible || _update is not { } model) return;
        if (model.CanIgnore && model.Error == null && !model.RequiresConfirmation) { ClearUpdate(); return; }
        Invalidate();
        if (model.Installing) return;
        var kind = model.Error != null || model.RequiresConfirmation ? NoticeKind.Warning
            : model.IsReady ? NoticeKind.Success : NoticeKind.Info;
        string label = model.Error ?? (model.IsReady ? Texts.UpdateReadyNotice.FormatNoThrow(model.Tag)
            : model.RequiresConfirmation ? Texts.AppUpdateAvailable
            : Texts.UpdateInBackground.FormatNoThrow(model.Tag, model.ProgressText));
        double? progress = model.IsDownloading && !model.Indeterminate ? model.Percent / 100 : null;
        if (_background?.Kind == kind && model.IsDownloading)
        {
            // Keep the header link, but don't resurrect a dismissed card on every progress report.
            _background.SetProgress(progress);
            if (_background.Text != label) _background.Renew(label);
            return;
        }
        _background?.Dismiss();
        bool ready = kind == NoticeKind.Success;
        _background = _notices?.ShowAction(label, ready ? Texts.RestartAndUpdate : Texts.ViewUpdate,
            ready ? () => _ = model.InstallAsync(ApplyUpdateAsync) : ShowUpdate, Fallback, kind,
            ready ? NoticeActionStyle.Primary : NoticeActionStyle.Ghost, progress: progress);
    });

    private void ClearUpdate()
    {
        _checker?.Cancel();
        _background?.Dismiss();
        _background = null;
        _updateVisible = false;
        _update?.Dispose();
        _update = null;
        if (!_disposed) Invalidate();
    }
}
