using System.ComponentModel;
using AwAUI;
using AwAUI.Platform;
using AwAUI.UI;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Services;
using FireAxe.Resources;
using FireAxe.ViewModels;
using C = AwAUI.Controls;
using Icons = FireAxe.AwAUIApp.Theme.FireAxeIcons;

namespace FireAxe.AwAUIApp.Views;

internal sealed partial class DeploymentWindow : ToolWindowContent
{
    private readonly bool _isSandbox;
    private readonly ThumbnailCacheService _thumbs;
    private readonly Action<DeploymentDecision>? _decide;
    private readonly Func<Task> _rollback;
    private readonly Func<bool> _canRollback;
    private readonly Func<Task> _push;
    private readonly Func<bool> _canPush;
    private Func<object?, Node>? _template;
    internal DeploymentViewModel Model { get; }
    internal bool DisablePreview { get; set; }

    public DeploymentWindow(LibrarySession session, AppState state, ThumbnailCacheService thumbs, Action<AddonNode> locate,
        Func<Task> push, Func<Task> rollback, Func<bool> canRollback, Action<DeploymentDecision>? decide = null, Func<bool>? canPush = null) : base(state)
    {
        _isSandbox = session.IsSandbox;
        _thumbs = thumbs;
        _decide = decide;
        _rollback = rollback;
        _canRollback = canRollback;
        _push = push;
        _canPush = canPush ?? (() => !State.AutoPushMode);
        Model = new(session.Library, decide != null, locate, Post);
    }

    protected override void OnMount()
    {
        base.OnMount();
        Model.PropertyChanged += Changed;
        Run(Model.RefreshAsync);
    }
    private void Changed(object? sender, PropertyChangedEventArgs args) => Post(Refresh);
    protected override void Cleanup()
    {
        Model.PropertyChanged -= Changed;
        Model.Dispose();
    }
    protected override void Escape()
    {
        if (_decide != null) _decide(DeploymentDecision.Cancel);
        else base.Escape();
    }
    internal void ConfirmPush()
    {
        if (Disposed || Model.Busy || Model.Report == null || !_canPush()) return;
        if (_decide != null) _decide(DisablePreview ? DeploymentDecision.DisableAndPush : DeploymentDecision.Push);
        else Run(_push);
    }

    private Node RenderRow(object? value)
    {
        var row = (DeploymentRow)value!;
        var arrow = Icons.Make(row.Expanded ? Icons.ArrowDown : Icons.ArrowRight, 14);
        void Toggle() { row.Expanded = !row.Expanded; Refresh(); }
        if (row is DeploymentGroupHeaderRow group)
        {
            var head = ActionButton(group.Title, Toggle, content: Box("fa-inline", arrow, T(group.Title, "fa-section-title")));
            head.Class = "fa-tool-row";
            return head;
        }
        var entry = (DeploymentEntryRow)row;
        var title = Box("fa-inline", Tip(entry.Title, T(entry.Title, "fa-tool-clipped fa-grow")));
        if (!string.IsNullOrEmpty(entry.Badge)) title.Children.Add(T(entry.Badge, "fa-tool-warning"));
        var path = entry.Target ?? "";
        int width = Math.Clamp((int)((Root!.ViewportSize.Width - 240) / 8), 24, 240);
        var display = DeploymentPathText.Fit(path, candidate => candidate.Length <= width);
        var description = ActionButton(entry.Title, Toggle, content: Box("fa-stack fa-grow", title,
            Tip(path, T(display, "fa-tool-clipped fa-tool-muted"))));
        description.Class = "fa-grow";
        var line = Box("fa-tool-row", LocateButton(entry.Addon, _thumbs, _ => entry.Jump(), _isSandbox), description, T(entry.Order),
            ActionButton(entry.Title, Toggle, content: arrow));
        if (!row.Expanded) return line;
        return Box("fa-stack", line, Box("fa-tool-footer",
            ActionButton(Texts.DeploymentRevealLink, () => Reveal(entry.LinkPath!), entry.CanRevealLink),
            ActionButton(Texts.DeploymentRevealTarget, () => Reveal(path), entry.CanRevealTarget),
            ActionButton(Texts.DeploymentCopyTarget, () => Run(() => new AwAuiClipboardService(Platform).SetTextAsync(path, Lifetime)), entry.CanCopy, true)));
    }

    protected override Node Build()
    {
        var model = Model;
        var body = WindowBody(ToolWindowHeader(Icons.DeploymentPreview, Texts.DeploymentTitle,
            action: ActionButton(Texts.Refresh, () => Run(model.RefreshAsync), !model.Busy)), T(Texts.DeploymentNotice));
        if (model.Busy) body.Children.Add(new C.ProgressBar { IsIndeterminate = State.Animations });
        if (model.Stale) body.Children.Add(T(Texts.DeploymentStale, "fa-tool-warning"));
        if (model.Warning.Length != 0) body.Children.Add(T(model.Warning, "fa-tool-muted"));
        if (model.Report is { } r)
        {
            static Node Count(string label, int count, string tone) =>
                Box("fa-stack fa-grow", T(count.ToString(), tone), T(label));
            body.Children.Add(Box("fa-inline", Count(Texts.DeploymentToAdd, r.ToAdd, "fa-tool-ok"),
                Count(Texts.DeploymentToRemove, r.ToRemove, "fa-tool-error"), Count(Texts.DeploymentUnchanged, r.Unchanged, "fa-tool-badge"),
                Count(Texts.DeploymentOrderChanged, r.OrderChanged, "fa-tool-warning"), Count(Texts.DeploymentAnomalies, r.Diagnostics.Length, "fa-tool-warning")));
            body.Children.Add(T(Texts.DeploymentOrder, "fa-tool-muted"));
        }
        body.Children.Add(new C.ItemsRepeater
        {
            Class = "fa-tool-scroll fa-tool-list", ItemsSource = model.VisibleRows.ToArray(),
            ItemHeight = model.VisibleRows.OfType<DeploymentEntryRow>().Any(e => e.Expanded) ? 112 : 62,
            ItemTemplate = _template ??= RenderRow, ItemKey = static item => item!
        });
        var footer = Box("fa-tool-footer");
        if (_decide != null)
        {
            footer.Children.Add(Tip(Texts.DeploymentDisableTip, Check(Texts.DeploymentDisable, DisablePreview,
                on => { DisablePreview = on; Refresh(); }, !model.Busy)));
            footer.Children.Add(ActionButton(Texts.Cancel, Escape));
        }
        else footer.Children.Add(ActionButton(Texts.PushRollbackTip, () => Run(_rollback), !model.Busy && _canRollback()));
        footer.Children.Add(ActionButton(Texts.Push, ConfirmPush, !model.Busy && model.Report != null && _canPush(), true));
        body.Children.Add(footer);
        return body;
    }
}

internal sealed partial class PushPermissionWindow(AppState state, Action<bool> close) : ToolWindowContent(state)
{
    protected override void Accept() => Escape();
    protected override void Escape() => CloseDialog(() => close(false));
    protected override Node Build() => DialogBody(Texts.Warning, FireAxeDialogSemantic.Warning, Texts.PushPermissionDenied,
        DialogButton(Texts.DeveloperModeHelp, () =>
            Run(() => new AwAuiLauncherService(Platform).LaunchUriAsync(new Uri(
                $"https://learn.microsoft.com/{(State.English ? "en-us" : "zh-cn")}/windows/advanced-settings/developer-mode"), Lifetime))),
        DialogButton(Texts.RestartAsAdministrator, () => CloseDialog(() => close(true))),
        DialogButton(Texts.Cancel, Escape, primary: true));
}

internal static class DeploymentPathText
{
    public static string Fit(string path, Func<string, bool> fits)
    {
        if (fits(path)) return path;
        int low = 0, high = path.Length - 1;
        string best = "…";
        while (low <= high)
        {
            int keep = (low + high) / 2;
            int head = Math.Min(keep / 3, 16);
            var candidate = path[..head] + "…" + path[(path.Length - keep + head)..];
            if (fits(candidate))
            {
                best = candidate;
                low = keep + 1;
            }
            else high = keep - 1;
        }
        return best;
    }
}
