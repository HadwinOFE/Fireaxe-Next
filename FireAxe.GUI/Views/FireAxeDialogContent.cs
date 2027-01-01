using AwAUI;
using AwAUI.UI;
using AwAUI.Platform;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Services;
using FireAxe.Resources;
using FireAxe.ViewModels;
using C = AwAUI.Controls;
using Icons = FireAxe.AwAUIApp.Theme.FireAxeIcons;

namespace FireAxe.AwAUIApp.Views;

internal enum FireAxeDialogSemantic { Info, Success, Warning, Error, Confirm, Danger, Exception }

internal partial class FireAxeDialogContent(AppState state, string title, string message,
    FireAxeDialogSemantic semantic, Action<bool> close, Exception? error = null, string? logs = null,
    string? proceed = null, string? dismiss = null, Action? discard = null) : ToolWindowContent(state)
{
    internal FireAxeDialogSemantic Semantic => semantic;
    internal bool Expanded { get; private set; }
    internal string? CopyStatus { get; private set; }
    internal string? Details { get; } = error?.ToString();
    private bool Asking => semantic is FireAxeDialogSemantic.Confirm or FireAxeDialogSemantic.Danger || dismiss != null;

    internal async Task CopyDetailsAsync()
    {
        if (Details == null) return;
        try
        {
            CopyStatus = await new AwAuiClipboardService(Platform).SetTextAsync(Details, Lifetime)
                ? Texts.ErrorDetailsCopied : Texts.CopyErrorDetailsFailed;
        }
        catch (Exception) { CopyStatus = Texts.CopyErrorDetailsFailed; }
        Refresh();
    }

    protected virtual void Finish(bool result) => CloseDialog(() => close(result));
    private bool DefaultDismiss => semantic == FireAxeDialogSemantic.Danger || (semantic == FireAxeDialogSemantic.Error && Asking);
    protected override void Accept() => Finish(!DefaultDismiss);
    protected override void Escape() => Finish(false);
    protected virtual Node? Extra() => null;
    protected override Node Build()
    {
        var actions = new List<Node>();
        string summary = message;
        var extra = Extra();
        if (error != null)
        {
            var reason = ObjectExplanationManager.Default.Get(error, ExceptionExplanationScene.Notice);
            if (reason == error.Message || reason == Details) reason = Texts.ExceptionOccurMessage;
            if (summary.Length == 0) summary = reason;
            var panel = Box("fa-dialog-extra");
            if (message.Length != 0) panel.Children.Add(T(reason, "fa-selectable"));
            panel.Children.Add(T($"{error.GetType().Name}: {error.Message}", "fa-selectable"));
            if (logs != null) panel.Children.Add(T(Texts.ExceptionLogHint.FormatNoThrow(logs), "fa-tool-muted fa-selectable"));
            panel.Children.Add(DialogButton(Texts.Details, () => { Expanded = !Expanded; Refresh(); }));
            if (Expanded) panel.Children.Add(T(Details, "fa-dialog-details fa-selectable"));
            extra = panel;
            actions.Add(DialogButton(CopyStatus ?? Texts.CopyErrorDetails, () => Run(CopyDetailsAsync)));
        }
        if (discard != null) actions.Add(DialogButton(Texts.DiscardChanges, () => CloseDialog(discard), danger: true));
        actions.Add(DialogButton(proceed ?? (Asking ? Texts.Yes : Texts.Ok), () => Finish(true),
            primary: !DefaultDismiss, danger: semantic == FireAxeDialogSemantic.Danger));
        if (Asking) actions.Add(DialogButton(dismiss ?? Texts.No, Escape, primary: DefaultDismiss));
        return DialogBody(title, semantic, summary, extra, [.. actions]);
    }
}

internal sealed partial class ZipNameDialog : FireAxeDialogContent
{
    private readonly ZipNamePrompt _prompt;
    private int _encoding;
    internal bool Reuse { get; private set; } = true;
    internal ZipNameSelection Selection => new(_prompt.Options[_encoding].CodePage, Reuse);

    private readonly Action<ZipNameSelection?> _finish;

    internal ZipNameDialog(AppState state, ZipNamePrompt prompt, Action<ZipNameSelection?> finish)
        : base(state, Texts.ZipNameEncoding, Texts.ZipNameHint.FormatNoThrow(prompt.Archive),
            FireAxeDialogSemantic.Confirm, _ => { }, proceed: Texts.Confirm, dismiss: Texts.Cancel)
    {
        _prompt = prompt;
        _finish = finish;
    }

    protected override void Finish(bool ok)
    {
        ZipNameSelection? result = ok ? Selection : null;
        CloseDialog(() => _finish(result));
    }

    protected override Node Extra()
    {
        var form = Box("fa-dialog-extra",
            Combo(Texts.ZipNameEncoding, _prompt.Options.Select(option => option.Label).ToArray(), _encoding,
                i => { _encoding = i; Refresh(); }),
            new TextBlock(_prompt.Options[_encoding].Path) { Class = "fa-selectable", Id = "zipPreview" },
            Check(Texts.ZipReuseEncoding, Reuse, value => { Reuse = value; Refresh(); }));
        form.Id = "zipFilenameEncodingPicker";
        return form;
    }
}
