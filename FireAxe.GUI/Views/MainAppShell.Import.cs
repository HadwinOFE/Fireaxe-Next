using AwAUI.Graphics;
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
    private bool _fileDrag;
    private int _dragGeneration;
    private CancellationTokenSource? _operation;
    private ProgressDialog? _progress;
    private ZipNamePrompt? _zip;
    private DragVisual? _dropVisual;
    internal bool HasDialog => _zip != null || _progress != null || HostWindow?.IsModalBlocked == true;
    internal ZipNamePrompt? EncodingPrompt => _zip;

    private bool CanDrop(DragEvent e)
    {
        if (_closed || _session.Imports.IsBlocked || !e.AllowedEffects.HasFlag(DragDropEffects.Copy)) return false;
        foreach (var file in e.Data.Files)
        {
            if (!AddonImportQueue.IsSupportedFile(file.Path)) continue;
            try
            {
                var path = _session.CheckImportPath(file.Path);
                if (File.Exists(path)) return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        return false;
    }

    private void WireDrop(Div panel)
    {
        // AwAUI.Desktop.Windows maps Explorer CF_HDROP to DataTransfer.Files. The
        // source owns the system cursor image. This visual belongs to our drop target.
        void Over(DragEvent e)
        {
            _dragGeneration++;
            bool accept = CanDrop(e);
            e.Effect = accept ? DragDropEffects.Copy : DragDropEffects.None;
            e.PreventDefault();
            if (_fileDrag == accept) return;
            _fileDrag = accept;
            Invalidate();
        }
        panel.OnDragEnter = panel.OnDragOver = Over;
        panel.OnDragLeave = _ =>
        {
            int generation = _dragGeneration;
            Post(() => { if (generation == _dragGeneration && _fileDrag) { _fileDrag = false; Invalidate(); } });
        };
        panel.OnDrop = e =>
        {
            _dragGeneration++;
            _fileDrag = false;
            bool accept = CanDrop(e);
            e.Effect = accept ? DragDropEffects.Copy : DragDropEffects.None;
            e.PreventDefault();
            Invalidate();
            if (accept) _ = ImportFilesAsync(e.Data.Files.Select(f => f.Path).ToArray());
        };
    }

    private Node DropOverlay()
    {
        if (_dropVisual == null)
        {
            var bmp = new Bitmap(new PixelSize(28, 28), PixelFormat.Rgba8888);
            var color = Color.Parse(_state.Dark ? "#4C82FF" : "#3370FF");
            for (int y = 0; y < 28; y++)
            {
                var row = bmp.GetRow(y);
                row.Clear();
                for (int x = 0; x < 28; x++)
                {
                    if (x < 4 || x > 23 || y < 4 || y > 23 || x is < 12 or > 15 && y is < 12 or > 15) continue;
                    row[x * 4] = (byte)(color.R * 255);
                    row[x * 4 + 1] = (byte)(color.G * 255);
                    row[x * 4 + 2] = (byte)(color.B * 255);
                    row[x * 4 + 3] = 255;
                }
            }
            _dropVisual = new DragVisual { Image = bmp, Anchor = new Point(14, 14) };
        }
        return Box("fa-drop-overlay", Box("fa-drop-card", Icons.Make(Icons.ArrowUpCircle, 28, "var(--fa-accent)"),
            new TextBlock(Texts.DropFilesToImportHint),
            new Image { Source = ImageSource.FromBitmap(_dropVisual.Image!), Width = 14, Height = 14 }));
    }

    private void ScanRoot() => _ = RunImport(null, null);
    private void ScanCurrent() => _ = RunImport(_currentGroup, null);
    internal Task ImportFilesAsync(string[] files) => RunImport(_currentGroup, files);

    private async Task RunImport(AddonGroup? group, string[]? files)
    {
        var session = _session;
        if (_leaving || _closed || _disposed || session.Imports.IsBlocked) return;
        var root = session.Library;
        // Queue progress and prompts in the same order as the Core queue.
        using var op = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var token = op.Token;
        ProgressDialog? progress = null;
        void Report(int i, int count, string name, int done, int total) => Post(() =>
        {
            if (_operation != op || token.IsCancellationRequested) return;
            progress?.View?.Report(done, total, count > 1
                ? Texts.DropImportExtractingProgressMulti.FormatNoThrow(i, count, name, done, total)
                : Texts.DropImportExtractingProgress.FormatNoThrow(name, done, total));
        });
        AddonRoot.ImportResult? result = null;
        List<string> summary = [];
        try
        {
            await _importGate.WaitAsync(token);
            try
            {
                if (_disposed || _leaving || root != _session.Root || session.Imports.IsBlocked) return;
                _operation = op;
                _progress = progress = new ProgressDialog(Tools, Texts.Import, files == null ? null : op.Cancel, token);
                var drop = files == null ? null : await session.ImportAsync(group, files, token, Report, p => ChooseEncoding(p, token));
                result = files == null ? await session.Imports.ScanAsync(group) : drop?.Import;
                if (drop != null) summary = DropMessages(drop);
                if (_disposed || root != _session.Root) return;
                if (result != null)
                {
                    root.Save();
                    root.Check();
                    Refresh();
                }
            }
            finally
            {
                if (_operation == op) { _operation = null; _progress = null; }
                try { if (progress != null) await progress.CloseAsync(); }
                finally { _importGate.Release(); }
            }
            if (_disposed || _leaving || root != _session.Root || (result == null && summary.Count == 0)) return;
            string message = result == null ? Texts.DropImportSummary : new AddonImportResultViewModel(result).Message;
            var key = "import-result-" + Guid.NewGuid().ToString("N");
            void Show()
            {
                if (!_leaving && !_disposed && _session.Root == root)
                    _toolWindows.OpenOrActivate(new(key, Texts.Import, 660, 420, 420, 220, session.Root),
                        () => new AddonImportResultWindow(Tools, result, summary));
            }
            var kind = result?.HasFailure == true || summary.Count > 0 ? NoticeKind.Warning
                : result?.Items.Count == 0 ? NoticeKind.Info : NoticeKind.Success;
            _notices?.ShowAction(message, Texts.Details, Show, Fallback, kind,
                details: summary.Count > 0 ? string.Join(Environment.NewLine, summary) : null);
            Show();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { Error(ex); }
    }

    private readonly SemaphoreSlim _importGate = new(1, 1);

    private static List<string> DropMessages(DropImportResult drop)
    {
        var messages = new List<string>();
        if (drop.SkippedFileNames.Count > 0)
        {
            messages.Add(Texts.DropImportSkippedExistingFilesMessage.FormatNoThrow(drop.SkippedFileNames.Count, string.Join(", ", drop.SkippedFileNames)));
        }
        if (drop.FailedArchiveNames.Count > 0)
        {
            messages.Add(Texts.DropImportArchiveFailedMessage.FormatNoThrow(string.Join(", ", drop.FailedArchiveNames)));
        }
        if (drop.NoVpkArchiveNames.Count > 0)
        {
            messages.Add(Texts.DropImportArchiveNoVpkMessage.FormatNoThrow(string.Join(", ", drop.NoVpkArchiveNames)));
        }
        if (drop.UnsafeEntryKeys.Count > 0)
        {
            messages.Add(Texts.DropImportUnsafeEntryMessage.FormatNoThrow(string.Join(", ", drop.UnsafeEntryKeys)));
        }
        if (drop.FailedFileNames.Count > 0)
        {
            messages.Add(Texts.DropImportEntryExtractFailedMessage.FormatNoThrow(string.Join(", ", drop.FailedFileNames)));
        }
        if (drop.IgnoredFileCount > 0)
        {
            messages.Add(Texts.DropImportIgnoredFilesMessage.FormatNoThrow(drop.IgnoredFileCount));
        }

        return messages;
    }

    internal async Task<ZipNameSelection?> ChooseEncoding(ZipNamePrompt prompt, CancellationToken token)
    {
        if (prompt.Options.Count == 0 || _disposed || token.IsCancellationRequested) return null;
        var answer = new TaskCompletionSource<ZipNameSelection?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel = token.Register(() => answer.TrySetResult(null));
        Post(async () =>
        {
            if (token.IsCancellationRequested) return;
            _zip = prompt;
            try
            {
                var selection = await _toolWindows.ShowDialogAsync<ZipNameSelection?>(
                    new("zip-encoding", Texts.ZipNameEncoding, 520, 160, 320, 120, _session.Root, _progress?.View?.OwnerForPrompt, CompactDialog: true),
                    close => new ZipNameDialog(_state, prompt, close), token);
                answer.TrySetResult(selection);
            }
            catch (OperationCanceledException) { answer.TrySetResult(null); }
            catch (Exception ex) { answer.TrySetException(ex); }
            finally { if (_zip == prompt) _zip = null; }
        });
        return await answer.Task.ConfigureAwait(false);
    }

    private void CancelImport()
    {
        _operation?.Cancel();
        if (_disposed) _dropVisual?.Image?.Dispose();
    }

    private async Task<string?> SaveTarget(string title, string name)
    {
        var pick = await new AwAuiFilePicker(Platform).PickSaveFileAsync(title, name, _lifetime.Token);
        if (pick.Status is FilePickStatus.Failed or FilePickStatus.Unsupported)
            Notify(pick.Error?.Message ?? Texts.FolderPickerUnavailable, NoticeKind.Warning);
        if (!pick.IsOk || pick.Value == null || _disposed) return null;
        return CheckSaveTarget(pick.Value);
    }

    private string CheckSaveTarget(string output)
    {
        string path = Path.GetFullPath(output);
        if (!_session.IsSandbox) return path;
        string parent = Path.GetDirectoryName(path) ?? throw new InvalidFilePathException(path);
        if (parent.Equals(_session.Profile.RootDirectory, StringComparison.OrdinalIgnoreCase)) SandboxProfilePaths.RejectLink(parent);
        else SandboxProfilePaths.CheckImportPath(_session.Profile.RootDirectory, parent);
        if (File.Exists(path) || Directory.Exists(path) ||
            path.StartsWith(_session.Profile.LibrariesDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException(Texts.FileNameExists);
        return path;
    }

    private async void ExportSelected()
    {
        var items = Selected.ToArray();
        try
        {
            var target = await SaveTarget(Texts.ExportSelectedItemsAsAddonRootFile, "FireAxe.addonroot");
            if (target == null || !Selected.SequenceEqual(items)) return;
            var save = new AddonRootSave { Nodes = items.Select(n => n.CreateSave()).ToArray() };
            FileSystemUtils.AtomicWriteAllText(target, AddonRoot.Serialize(save));
            _notices?.ShowAction(Texts.ExportSucceeded.FormatNoThrow(target), Texts.OpenDirectory,
                () => OpenInExplorer(Path.GetDirectoryName(target)!), Fallback, NoticeKind.Success, details: target);
        }
        catch (Exception ex) { Error(ex); }
    }

    private async void ImportRootFile()
    {
        var session = _session;
        var group = _currentGroup;
        var root = session.Root;
        try
        {
            var selected = await new AwAuiFilePicker(Platform).PickFilesAsync(Texts.ImportAddonRootFile, false, _lifetime.Token);
            if (selected.Status is FilePickStatus.Failed or FilePickStatus.Unsupported)
                Notify(selected.Error?.Message ?? Texts.FolderPickerUnavailable, NoticeKind.Warning);
            if (!selected.IsOk || selected.Value?.FirstOrDefault() is not { } path ||
                session != _session || _disposed || group != _currentGroup) return;
            if (root == null || root != _session.Root || _leaving || session.Imports.IsBlocked) return;
            var nodes = AddonRoot.Deserialize(File.ReadAllText(session.CheckImportPath(path))).Nodes;
            using var hold = root.BlockAutoCheck();
            var imported = AddonNode.Create<AddonGroup>(root, group);
            imported.Name = imported.Parent.GetUniqueChildName(Texts.ImportedGroup);
            foreach (var item in nodes) AddonNode.LoadSave(item, root, imported);
            root.Save();
            ResetFilters([imported]);
            root.Check();
        }
        catch (Exception ex) { Error(ex); }
    }
}
