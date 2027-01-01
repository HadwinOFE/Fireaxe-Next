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

internal sealed partial class OperationsProgressWindow(AppState state, string title, Action? cancel, Action<bool> finish)
    : ToolWindowContent(state)
{
    internal int Completed { get; private set; }
    internal int Total { get; private set; }
    internal bool Done { get; private set; }
    internal Window? OwnerForPrompt => HostWindow;
    private bool _cancelled;
    private string? _message;
    private sealed record Operation(int Index, string Message, bool Failure);
    private readonly List<Operation> _log = [];
    private ToolList<Operation>? _list;
    internal int Failures { get; private set; }

    internal void RecordDeletion(string path, Exception? error)
    {
        if (Disposed || Done) return;
        if (error != null) Failures++;
        var message = error == null ? Texts.OperationsProgress_Deletion_OperationSucceeded.FormatNoThrow(path)
            : Texts.OperationsProgress_Deletion_OperationFailed.FormatNoThrow(path, ObjectExplanationManager.Default.Get(error));
        _log.Add(new(_log.Count, message, error != null));
        Refresh();
    }

    private static Node Row(Operation item) => Tip(item.Message, T(item.Message, item.Failure
        ? "fa-tool-error fa-tool-clipped fa-selectable" : "fa-tool-clipped fa-selectable"));

    internal void Report(int completed, int total, string message)
    {
        if (Disposed || Done) return;
        Completed = completed;
        Total = total;
        _message = message;
        Refresh();
    }

    internal void Cancel()
    {
        if (Disposed || Done || _cancelled || cancel == null) return;
        _cancelled = true;
        cancel();
        Refresh();
    }

    internal void Complete(bool autoClose = true)
    {
        if (Disposed || Done) return;
        Done = true;
        if (autoClose) finish(!_cancelled);
        else Refresh();
    }

    protected override void Cleanup()
    {
        if (!Done && !_cancelled) cancel?.Invoke();
    }
    protected override void Accept() { if (Done) finish(!_cancelled); }
    protected override void Escape() { if (Done) Accept(); else Cancel(); }

    protected override Node Build()
    {
        var body = WindowBody(ToolWindowHeader(Icons.Sync, title),
            Box(_log.Count == 0 ? "fa-stack fa-tool-scroll" : "fa-stack", T(_message ?? title, "fa-selectable"),
                new C.ProgressBar { Maximum = Math.Max(1, Total), Value = Completed,
                    IsIndeterminate = !Done && Total <= 0 && State.Animations }));
        if (_log.Count > 0) body.Children.Add((_list ??= new(o => o.Index, Row, 32)).View(_log.ToArray()));
        body.Children.Add(Box("fa-tool-footer", Done ? ActionButton(Texts.Confirm, Accept, primary: true)
            : ActionButton(Texts.Cancel, Cancel, cancel != null && !_cancelled)));
        return body;
    }
}

// The work owns the modal. Closing a progress window requests cancellation, never commits a decision.
internal sealed class ProgressDialog
{
    private readonly Task<bool> _result;
    internal OperationsProgressWindow? View { get; }
    internal ProgressDialog(LibraryTools tools, string title, Action? cancel, CancellationToken token, Window? owner = null)
    {
        OperationsProgressWindow? view = null;
        _result = tools.Windows.ShowDialogAsync<bool>(new("operations-progress", title, 520, 240, 420, 180,
            tools.Session.Root, owner), close => view = new OperationsProgressWindow(tools.State, title, cancel, close), token);
        View = view;
    }

    internal async Task CloseAsync()
    {
        View?.Complete(autoClose: View.Failures == 0);
        try { await _result; }
        catch (OperationCanceledException) { }
    }
}

internal sealed partial class AddonImportResultWindow(LibraryTools tools, AddonRoot.ImportResult? result,
    IReadOnlyList<string> summary) : LibraryToolWindow(tools)
{
    private sealed record Entry(int Index, string Text, AddonNode? Node, bool Failed);
    private ToolList<Entry>? _list;
    private Entry[] _rows = [];
    internal string Message { get; } = result == null ? Texts.DropImportSummary : new AddonImportResultViewModel(result).Message;

    protected override void OnMount()
    {
        base.OnMount();
        var rows = new List<Entry>();
        foreach (var item in result?.Items ?? [])
        {
            var path = item.RelativeFilePath;
            var node = item.Success ? item.Addon : null;
            if (item.NewRelativeFilePath is { } renamed)
                rows.Add(new(rows.Count, Texts.RenamedItemTo.FormatNoThrow(path, renamed), node, false));
            rows.Add(new(rows.Count, item.Success ? Texts.ItemImportedSuccessfully.FormatNoThrow(path)
                : Texts.ItemFailedToImportWithError.FormatNoThrow(path, ObjectExplanationManager.Default.Get(item.Exception)),
                node, !item.Success));
        }
        foreach (var line in summary) rows.Add(new(rows.Count, line, null, true));
        _rows = rows.ToArray();
    }

    private Node Row(Entry entry)
    {
        var row = Box("fa-tool-row", Box("fa-grow", Tip(entry.Text,
            T(entry.Text, entry.Failed ? "fa-tool-error fa-selectable fa-tool-clipped" : "fa-selectable fa-tool-clipped"))));
        if (entry.Node is { } node)
        {
            row.Children.Add(ActionButton(Texts.LocateAddon, () => Locate(node), node.IsValid));
            row.OnClick = _ => Locate(node);
        }
        return row;
    }
    protected override Node Build()
    {
        var body = WindowBody(ToolWindowHeader(result?.HasFailure == true || summary.Count > 0 ? Icons.Warning : Icons.Import,
            Texts.Import), T(Message, "fa-selectable"), (_list ??= new(x => x.Index, Row, 50)).View(_rows),
            Box("fa-tool-footer", ActionButton(Texts.Confirm, Escape, primary: true)));
        body.Id = "addonImportResultWindow";
        return body;
    }
}
