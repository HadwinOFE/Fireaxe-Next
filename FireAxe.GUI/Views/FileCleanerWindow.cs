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

public enum FileCleanerSortMethod
{
    FileSize,
    RelativePath,
    LastWriteTime,
}

internal sealed partial class FileCleanerWindow(LibraryTools tools) : LibraryToolWindow(tools)
{
    internal sealed record StagedItem(string Path, string RelativePath, long? FileSize, DateTime? LastWriteTime)
    {
        internal bool Deleting;
        internal Exception? Error;
    }

    private readonly Dictionary<string, StagedItem> _items = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<AddonNode> _sources = [];
    private ToolList<StagedItem>? _list;
    private ToolList<AddonNode>? _sourceList;
    internal FileCleanerSortMethod SortMethod { get; set; }
    internal bool IsAscendingOrder { get; set; }
    internal StagedItem[] StagedItems => _items.Values.Order(CreateComparer(SortMethod, IsAscendingOrder)).ToArray();
    internal long TotalFileSize => _items.Values.Sum(i => i.FileSize ?? 0);
    internal void Retain(StagedItem item) { _items.Remove(item.Path); Refresh(); }
    internal void RetainAll() { _items.Clear(); Refresh(); }
    private bool _busy;
    internal string? Summary { get; private set; }
    internal bool IsGlobalSearch { get; set; } = true;
    internal int Count => _items.Count;
    private IEnumerable<AddonNode> ActualSourceAddons => IsGlobalSearch ? Library.Nodes : _sources.Where(n => n.IsValid && !n.IsPendingDeletion);
    private bool IsGame(string path)
    {
        var game = Tools.Session.IsSandbox ? Tools.Session.DefaultGamePath : Tools.Session.GamePath;
        return game.Length != 0 && (path.Equals(game, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(game + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
    }

    private static IEnumerable<string> EmptyDirectories(string dir) =>
        Directory.EnumerateDirectories(dir, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint
        }).Where(FileSystemUtils.IsDirectoryEmpty);

    internal bool TryAddStagedItem(string path)
    {
        path = Tools.Session.CheckLibraryFile(path);
        if (IsGame(path) || _items.ContainsKey(path)) return false;
        var file = new FileInfo(path);
        _items.Add(path, new(path, FileSystemUtils.NormalizePath(Path.GetRelativePath(Library.DirectoryPath, path)),
            file.Exists ? file.Length : null, Path.Exists(path) ? File.GetLastWriteTimeUtc(path) : null));
        return true;
    }

    private static IComparer<StagedItem> CreateComparer(FileCleanerSortMethod method, bool ascending)
    {
        int CompareValues<T>(T? left, T? right) where T : struct, IComparable<T>
        {
            if (!left.HasValue || !right.HasValue)
                return right.HasValue.CompareTo(left.HasValue);
            return ascending ? left.Value.CompareTo(right.Value) : right.Value.CompareTo(left.Value);
        }

        return Comparer<StagedItem>.Create((left, right) =>
        {
            int result = method switch
            {
                FileCleanerSortMethod.FileSize => CompareValues(left.FileSize, right.FileSize),
                FileCleanerSortMethod.LastWriteTime => CompareValues(left.LastWriteTime, right.LastWriteTime),
                _ => 0,
            };
            if (result != 0) return result;

            // Equal sizes and timestamps always use ascending paths, even in descending order.
            var paths = StringComparer.OrdinalIgnoreCase;
            return method == FileCleanerSortMethod.RelativePath && !ascending
                ? paths.Compare(right.RelativePath, left.RelativePath)
                : paths.Compare(left.RelativePath, right.RelativePath);
        });
    }

    public int FindAllCleanable()
    {
        int count = 0;
        count += FindRedundantVpkFiles();
        count += FindDownloadTempFiles();
        count += FindEmptyDirectories();
        return count;
    }

    public int FindRedundantVpkFiles()
    {
        int count = 0;
        foreach (var addon in ActualSourceAddons.SelectMany(addon => addon.GetSelfAndDescendants()))
        {
            if (addon is WorkshopVpkAddon workshopVpkAddon)
            {
                var report = workshopVpkAddon.RequestDeleteRedundantVpkFiles();
                foreach (var file in report.Files)
                {
                    if (TryAddStagedItem(file))
                    {
                        count++;
                    }
                }
            }
        }
        return count;
    }

    public int FindDownloadTempFiles()
    {
        int count = 0;
        foreach (var addon in ActualSourceAddons.SelectMany(addon => addon.GetSelfAndDescendants()))
        {
            if (addon is WorkshopVpkAddon)
            {
                var dir = addon.FullFilePath;
                if (Directory.Exists(dir))
                {
                    foreach (var file in EnumerateDownloadTempFilesInDirectory(dir))
                    {
                        if (TryAddStagedItem(file))
                        {
                            count++;
                        }
                    }
                }
            }
        }
        return count;
    }

    public int FindEmptyDirectories()
    {
        int count = 0;
        var addonRoot = Library;

        bool DirectoryMatchExistingAddonNode(string dir)
            => addonRoot.TryGetNodeByPath(addonRoot.ConvertFilePathToNodePath(dir)) is not null;

        if (IsGlobalSearch)
        {
            string rootDir = addonRoot.DirectoryPath;
            foreach (string dir in Directory.EnumerateDirectories(rootDir))
            {
                string dirName = Path.GetFileName(dir);
                if (dirName.StartsWith('.') || IsGame(dir) || File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))
                {
                    continue;
                }

                if (FileSystemUtils.IsDirectoryEmpty(dir))
                {
                    if (!DirectoryMatchExistingAddonNode(dir))
                    {
                        if (TryAddStagedItem(dir))
                        {
                            count++;
                        }
                    }
                    continue;
                }

                foreach (string subDir in EmptyDirectories(dir))
                {
                    if (DirectoryMatchExistingAddonNode(subDir))
                    {
                        continue;
                    }
                    if (TryAddStagedItem(subDir))
                    {
                        count++;
                    }
                }
            }
        }
        else
        {
            foreach (var addon in ActualSourceAddons)
            {
                string dir = addon.FullFilePath;
                if (Directory.Exists(dir))
                {
                    foreach (string subDir in EmptyDirectories(dir))
                    {
                        if (DirectoryMatchExistingAddonNode(subDir))
                        {
                            continue;
                        }
                        if (TryAddStagedItem(subDir))
                        {
                            count++;
                        }
                    }
                }
            }
        }

        return count;
    }

    private bool IsActiveDownloadFile(string file)
    {
        if (!ResumeRecord.IsDownloadTempFileName(Path.GetFileName(file))) return false;
        IDownloadService service;
        try { service = Library.DownloadService; }
        catch (InvalidOperationException) { return false; } // No service configured yet.

        string fullPath = Path.GetFullPath(file);
        return service is DownloadService downloads && downloads.ActiveDownloadItems.Any(item => ResumeRecord.TempFiles(Path.GetFullPath(item.FilePath))
            .Contains(fullPath, StringComparer.OrdinalIgnoreCase));
    }

    private IEnumerable<string> EnumerateDownloadTempFilesInDirectory(string dir)
    {
        foreach (string file in Directory.EnumerateFiles(dir))
        {
            if (ResumeRecord.IsDownloadTempFileName(Path.GetFileName(file)) && !IsActiveDownloadFile(file))
            {
                yield return file;
            }
        }
    }

    private bool StillCleanable(StagedItem item)
    {
        var path = Tools.Session.CheckLibraryFile(item.Path);
        if (IsGame(path) || File.GetLastWriteTimeUtc(path) != item.LastWriteTime || IsActiveDownloadFile(path)) return false;
        if (Directory.Exists(path)) return FileSystemUtils.IsDirectoryEmpty(path) &&
            Library.TryGetNodeByPath(Library.ConvertFilePathToNodePath(path)) == null;
        if (new FileInfo(path).Length != item.FileSize) return false;
        if (ResumeRecord.IsDownloadTempFileName(Path.GetFileName(path))) return true;
        return Library.GetDescendants().OfType<WorkshopVpkAddon>().Any(a => !a.IsPendingDeletion &&
            string.Equals(a.FullFilePath, Path.GetDirectoryName(path), StringComparison.OrdinalIgnoreCase) &&
            a.RequestDeleteRedundantVpkFiles().Files.Contains(path, StringComparer.OrdinalIgnoreCase));
    }

    internal Task DeleteAllAsync(Func<Task<bool>> confirm) => DeleteAsync(_items.Values.ToArray(), confirm);

    private async Task DeleteAsync(StagedItem[] items, Func<Task<bool>> confirm)
    {
        if (_busy || !Live || items.Length == 0 || !await confirm() || !Live || _busy) return;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Lifetime);
        var progress = items.Length > 1 ? new ProgressDialog(Tools, Texts.Deleting, stop.Cancel, Lifetime, HostWindow) : null;
        int succeeded = 0, failed = 0;
        _busy = true;
        try
        {
            foreach (var item in items)
            {
                if (!Live || stop.IsCancellationRequested) break;
                item.Deleting = true;
                item.Error = null;
                Refresh();
                try
                {
                    if (!StillCleanable(item)) throw new IOException(Texts.DeletionUnavailable);
                    await Task.Run(() => FileSystemUtils.MoveToRecycleBin(item.Path));
                    _items.Remove(item.Path);
                    succeeded++;
                }
                catch (Exception ex) { item.Error = ex; failed++; }
                finally { item.Deleting = false; }
                progress?.View?.RecordDeletion(item.RelativePath, item.Error);
                progress?.View?.Report(succeeded + failed, items.Length, (failed == 0
                    ? Texts.OperationsProgress_Deletion_Progress : Texts.OperationsProgress_Deletion_ProgressWithFailure)
                    .FormatNoThrow(succeeded + failed, items.Length, failed));
            }
        }
        finally
        {
            _busy = false;
            Summary = (failed == 0 ? Texts.OperationsProgress_Deletion_Done : Texts.OperationsProgress_Deletion_DoneWithFailure)
                .FormatNoThrow(succeeded, failed);
            progress?.View?.Report(succeeded + failed, items.Length, Summary);
            if (progress != null) await progress.CloseAsync();
            Refresh();
        }
    }

    private Node Row(StagedItem item)
    {
        var row = Box("fa-tool-row", Box("fa-grow", Tip(item.RelativePath, Clip(item.RelativePath))));
        if (item.FileSize is long size) row.Children.Add(T(ProductionText.Bytes(size), "fa-tool-badge"));
        if (item.Deleting) row.Children.Add(BusyIndicator(Texts.Deleting));
        if (item.Error != null) row.Children.Add(Tip(item.Error.Message, T(Texts.DeletionFailed, "fa-tool-error")));
        row.Children.Add(ActionButton(Texts.ShowInFileExplorer, () => Reveal(item.Path, Settings), content: Icons.Make(Icons.Folder, 16)));
        row.Children.Add(ActionButton(Texts.Retain, () => Retain(item), !_busy));
        row.Children.Add(ActionButton(Texts.Delete, () => Run(() => DeleteAsync([item],
            () => Dialogs.ConfirmAsync(Texts.ConfirmDelete, item.RelativePath, true, Lifetime))), !_busy));
        return row;
    }

    private Node Source(AddonNode n) => Box("fa-tool-row", Caption(n.Name, n.NodePath),
        ActionButton(Texts.Remove, () => { _sources.Remove(n); Refresh(); }));

    protected override Node Build()
    {
        var items = StagedItems;
        var header = ToolWindowHeader(Icons.Broom, Texts.FileCleaner, Texts.ToolHelpFileCleaner,
            Texts.TotalFileSizeColon + ProductionText.Bytes(TotalFileSize),
            Box("fa-inline", ActionButton(Texts.RetainAll, RetainAll, !_busy && Count > 0),
                ActionButton(Texts.DeleteAll, () => Run(() => DeleteAllAsync(() =>
                    Dialogs.ConfirmAsync(Texts.ConfirmDelete, Texts.ConfirmDeleteAll, true, Lifetime))), !_busy && Count > 0)));
        var sources = Box("fa-inline", Check(Texts.GlobalSearch, IsGlobalSearch, value => { IsGlobalSearch = value; Refresh(); }));
        var body = WindowBody(header, sources);
        if (!IsGlobalSearch)
        {
            sources.Children.Add(T(Texts.SearchSources));
            sources.Children.Add(ActionButton(Texts.Add, () => Run(async () =>
            {
                if (await PickMany(Texts.AddSearchSource) is { } picked) _sources.UnionWith(picked);
            })));
            body.Children.Add(_sources.Count == 0 ? T(Texts.Empty) :
                (_sourceList ??= new(n => n.Id, Source, 50)).View(_sources.ToArray(), "fa-tool-log"));
        }
        Node Find(string title, Func<int> scan) => ActionButton(title,
            () => Run(() => Dialogs.ShowMessageAsync(title, Texts.ItemsFoundWithCount.FormatNoThrow(scan()), Lifetime)),
            !_busy && (IsGlobalSearch || _sources.Count > 0));
        body.Children.Add(Box("fa-wrap", Find(Texts.FindAllCleanable, FindAllCleanable),
            Find(Texts.FindRedundantVpkFiles, FindRedundantVpkFiles), Find(Texts.FindDownloadTempFiles, FindDownloadTempFiles),
            Find(Texts.FindEmptyDirectories, FindEmptyDirectories)));
        body.Children.Add(Box("fa-inline", T(Texts.FileCleanerItemCount.FormatNoThrow(Count), "fa-grow"),
            T(Texts.SortMethodLabel), Combo(Texts.SortMethodLabel, [Texts.Enum_FileCleanerSortMethod_FileSize,
                Texts.Enum_FileCleanerSortMethod_RelativePath, Texts.Enum_FileCleanerSortMethod_LastWriteTime],
                (int)SortMethod, i => { SortMethod = (FileCleanerSortMethod)i; Refresh(); }),
            ActionButton(IsAscendingOrder ? Texts.Ascending : Texts.Descending, () => { IsAscendingOrder = !IsAscendingOrder; Refresh(); },
                content: Icons.Make(IsAscendingOrder ? Icons.ArrowUp : Icons.ArrowDown, 14))));
        body.Children.Add(Count == 0 ? Empty(Icons.Broom, Texts.ToolEmptyFileCleaner) :
            (_list ??= new(i => i.Path, Row, 50)).View(items));
        if (Summary != null) body.Children.Add(T(Summary, "fa-selectable"));
        return body;
    }
}
