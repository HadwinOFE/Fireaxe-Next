using System.ComponentModel;
using AwAUI;
using AwAUI.UI;
using AwAUI.Platform;
using FireAxe.AwAUIApp.Platform;
using FireAxe.AwAUIApp.Services;
using FireAxe.Resources;
using C = AwAUI.Controls;
using Icons = FireAxe.AwAUIApp.Theme.FireAxeIcons;

namespace FireAxe.AwAUIApp.Views;

internal sealed partial class VpkAddonConflictListWindow(LibraryTools tools, Action openIgnoreManager)
    : LibraryToolWindow(tools)
{
    private static readonly string[] Directories = ["models/", "materials/", "sound/", "scripts/", "maps/"];
    internal static string[] Types => [Texts.ConflictIgnoreAll, Texts.ConflictIgnoreModels, Texts.ConflictIgnoreMaterials,
        Texts.ConflictIgnoreSounds, Texts.ConflictIgnoreScripts, Texts.ConflictIgnoreMaps, Texts.ConflictIgnoreOther];

    private enum Kind { Mod, Peers, Peer, Shared, Files, Batch, File, Detail, Participant, Pair, Diff, Legacy, Remove, Empty }
    private sealed record Row(Kind Kind, VpkAddon? Owner = null, VpkAddon? Addon = null, ConflictFile? File = null,
        string? Path = null, int Index = 0)
    {
        public object Key => (Kind, Owner?.Id, Addon?.Id, File?.File, Path, Index);
    }

    private readonly HashSet<object> _expanded = [], _collapsed = [];
    private readonly Dictionary<VpkAddon, ConflictBatchViewModel> _local = [];
    private HashSet<string> _visible = [];
    private Row[] _rows = [];
    private ToolList<Row>? _list;
    private Task<VpkAddonConflictResult>? _scan;
    private int _tab, _category, _queued;
    private string _search = "";
    private AddonNode[] _disabled = [];
    internal VpkAddonConflictResult? Result { get; private set; }
    internal ConflictBatchViewModel Batch => field ??= new(QueueRebuild);
    internal VpkAddon[] Mods { get; private set; } = [];
    internal bool Refreshing => _scan != null;

    protected override void OnMount()
    {
        base.OnMount();
        Library.PropertyChanged += CheckChanged;
        Scan();
    }

    private void CheckChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AddonRoot.CheckVpkAddonConflictsTask)
            && Library.CheckVpkAddonConflictsTask is { } task)
            Post(() => Observe(task));
    }

    internal void Scan()
    {
        if (Live) Observe(Library.CheckVpkAddonConflictsAsync());
    }

    private Task<VpkAddonConflictResult>? _lastObserved;
    private void Observe(Task<VpkAddonConflictResult> task)
    {
        if (!Live || task == _lastObserved) return;
        _lastObserved = _scan = task;
        Result = null;
        Filter(_search, _category);
        Run(async () =>
        {
            try
            {
                var result = await task.WaitAsync(Lifetime);
                Post(() =>
                {
                    if (task != _scan || !Live) return;
                    Result = result;
                    _scan = null;
                    Filter(_search, _category);
                });
            }
            catch
            {
                Post(() => { if (task == _scan) _scan = null; Refresh(); });
                throw;
            }
        });
    }

    protected override void Cleanup()
    {
        Library.PropertyChanged -= CheckChanged;
        Batch.Dispose();
        foreach (var batch in _local.Values) batch.Dispose();
    }

    private void QueueRebuild()
    {
        if (Interlocked.Exchange(ref _queued, 1) == 0)
            Post(() => { Interlocked.Exchange(ref _queued, 0); Rebuild(); });
    }

    internal void Filter(string search, int category)
    {
        _search = search;
        _category = category;
        foreach (var batch in _local.Values) batch.Dispose();
        _local.Clear();
        _expanded.Clear();
        _collapsed.Clear();
        Mods = [];
        _visible = [];
        var query = search.Trim();
        bool MatchesName(VpkAddon a) => a.IsValid && a.Name.Contains(query, StringComparison.OrdinalIgnoreCase);
        bool MatchesPath(string path) => path.Contains(query, StringComparison.OrdinalIgnoreCase);
        bool Category(string path)
        {
            int i = Array.FindIndex(Directories, d => path.StartsWith(d, StringComparison.OrdinalIgnoreCase));
            return category == 0 || category == (i < 0 ? Directories.Length + 1 : i + 1);
        }

        if (Result is { } result)
        {
            _visible = result.ConflictingFiles.Where(Category)
                .Where(p => MatchesPath(p) || result.GetConflictingAddons(p).Any(MatchesName))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            Mods = result.ConflictingAddons.Where(a => a.IsValid && result.GetConflictingFiles(a)
                .Any(p => _visible.Contains(p) && (MatchesName(a) || MatchesPath(p)))).ToArray();
            var files = _visible.Select(path => new ConflictFile(path, Library,
                result.GetConflictingAddons(path).Where(a => a.IsValid).ToArray(), result, QueueRebuild)).ToArray();
            Run(() => Batch.ResetAsync(files));
        }
        else Run(() => Batch.ResetAsync([]));
        Rebuild();
    }

    private ConflictBatchViewModel LocalBatch(VpkAddon addon)
    {
        if (_local.TryGetValue(addon, out var batch)) return batch;
        var result = Result!;
        batch = _local[addon] = new(QueueRebuild);
        var files = result.GetConflictingFiles(addon).Where(_visible.Contains).Select(p =>
            new ConflictFile(p, Library, [addon, .. result.GetConflictingAddons(addon, p).Where(a => a.IsValid)],
                result, QueueRebuild)).ToArray();
        Run(() => batch.ResetAsync(files));
        return batch;
    }

    private static void AddFiles(List<Row> rows, ConflictBatchViewModel batch, VpkAddon? owner = null)
    {
        foreach (var file in batch.Files)
        {
            if (!file.Visible) continue;
            rows.Add(new(Kind.File, owner, File: file));
            for (int i = 0; i < file.Details.Length; i++)
                rows.Add(new(Kind.Detail, owner, File: file, Index: i));
            if (!file.Expanded) continue;
            for (int i = 0; i < file.Participants.Length; i += 2)
                rows.Add(new(Kind.Participant, owner, file.Participants[i], file, Index: i));
            if (file.ShowSelectors || file.DiffMessage != null || file.Diff != null)
                rows.Add(new(Kind.Pair, owner, File: file));
            if (file.Diff is { } diff)
                for (int i = 0; i < diff.Lines.Count; i++)
                    rows.Add(new(Kind.Diff, owner, File: file, Index: i));
        }
    }

    // Flatten every expander into one viewport, including long lists of files and diff lines.
    private void Rebuild()
    {
        if (!Live) return;
        List<Row> rows = [];
        if (_tab == 1) AddFiles(rows, Batch);
        else if (Result is { } result)
        {
            foreach (var addon in Mods.Where(a => a.IsValid))
            {
                var mod = new Row(Kind.Mod, addon, addon);
                rows.Add(mod);
                if (!_expanded.Contains(mod.Key)) continue;
                var peers = new Row(Kind.Peers, addon);
                rows.Add(peers);
                if (!_collapsed.Contains(peers.Key))
                {
                    foreach (var (other, shared) in result.GetConflictingAddonsWithFiles(addon))
                    {
                        if (!other.IsValid || !shared.Any(_visible.Contains)) continue;
                        var peer = new Row(Kind.Peer, addon, other);
                        rows.Add(peer);
                        if (_expanded.Contains(peer.Key))
                            rows.AddRange(shared.Where(_visible.Contains).Select(p => new Row(Kind.Shared, addon, other, Path: p)));
                    }
                }
                var section = new Row(Kind.Files, addon);
                rows.Add(section);
                if (!_collapsed.Contains(section.Key))
                {
                    var batch = LocalBatch(addon);
                    rows.Add(new(Kind.Batch, addon));
                    AddFiles(rows, batch, addon);
                }
                var legacy = new Row(Kind.Legacy, addon);
                rows.Add(legacy);
                if (_collapsed.Contains(legacy.Key)) continue;
                if (addon.ConflictIgnoringFiles.Count == 0) rows.Add(new(Kind.Empty, addon));
                foreach (var path in addon.ConflictIgnoringFiles) rows.Add(new(Kind.Remove, addon, Path: path));
            }
        }
        _rows = rows.ToArray();
        Refresh();
    }

    internal void Prefer(VpkAddon addon)
    {
        if (Result is { } result) ConflictEdit(() => result.TryPrioritize(addon));
    }

    internal void Disable(VpkAddon addon)
    {
        if (Result is not { } result) return;
        ConflictEdit(() =>
        {
            if (result.TryDisable(addon)) _disabled = result.GetEffectiveEntries(addon).ToArray();
        });
    }

    internal void Enable()
    {
        ConflictEdit(() =>
        {
            foreach (var node in _disabled)
                if (node.IsValid && !node.IsPendingDeletion) node.IsEnabled = true;
            _disabled = [];
        });
    }

    internal void Ignore(VpkAddon addon)
    {
        if (addon.IsValid) ConflictEdit(() => addon.IsConflictCheckIgnored = true);
    }

    internal void IgnoreGlobal(string path) => SetRules([.. Settings.CustomVpkConflictIgnoreRules, path]);

    private async Task ChangeAll(VpkAddon owner, bool remove)
    {
        var result = Result;
        string question = remove ? Texts.ConfirmRemoveAllConflictIgnoringFiles : Texts.ConfirmIgnoreAllConflictingFiles;
        if (!await Dialogs.ConfirmAsync(Texts.Warning, question, true, Lifetime) ||
            !Live || !owner.IsValid || result == null || result != Result) return;
        ConflictEdit(() =>
        {
            if (remove) owner.ClearConflictIgnoringFiles();
            else foreach (var path in result.GetConflictingFiles(owner).Where(_visible.Contains).ToArray())
                owner.AddConflictIgnoringFile(path);
        });
    }

    private void Expand(Row row, bool initiallyOpen = false)
    {
        var set = initiallyOpen ? _collapsed : _expanded;
        if (!set.Add(row.Key)) set.Remove(row.Key);
        Rebuild();
    }

    private Node Participants(Row row)
    {
        var pair = Box("fa-inline", ConflictModCard(row));
        if (row.File!.Participants.ElementAtOrDefault(row.Index + 1) is { } other)
            pair.Children.Add(ConflictModCard(row with { Addon = other }));
        return pair;
    }

    private Node ConflictModCard(Row row)
    {
        var addon = row.Addon!;
        if (!addon.IsValid || Result is not { } result) return T(Texts.MissingAddon);
        bool expandable = row.Kind != Kind.Participant;
        string priority = Texts.ConflictIgnorePriority.FormatNoThrow(result.GetEffectivePriority(addon));
        var card = expandable ? ActionRow(false, () => Expand(row), Branch(addon.Name,
            _expanded.Contains(row.Key), () => Expand(row))) : Box("fa-tool-row fa-grow fa-conflict-participant");
        card.Children.Add(Thumbnail(addon, expandable ? Texts.LocateAddon : Texts.DependencyLocate));
        card.Children.Add(Box("fa-stack fa-grow", Clip(addon.Name), Box("fa-inline",
            T(addon.IsEnabledInHierarchy ? Texts.ConflictModEnabled : Texts.ConflictModDisabled,
                addon.IsEnabledInHierarchy ? "fa-tool-ok" : "fa-tool-muted"),
            Clip(addon.Group?.NodePath ?? addon.NodePath, true))));
        card.Children.Add(Tip(Texts.ConflictIgnoreEntries, T(priority, "fa-tool-muted")));
        Node Command(string label, AwAUI.Svg.SvgDocument icon, Action action) => expandable
            ? ActionButton(label, action)
            : Tip(label, ActionButton(label, action, content: Icons.Make(icon, 16)));
        card.Children.Add(Command(Texts.ConflictIgnorePrefer, Icons.ArrowUp, () => Prefer(addon)));
        card.Children.Add(Command(Texts.ConflictIgnoreDisable, Icons.Disabled, () => Disable(addon)));
        card.Children.Add(Command(Texts.ConflictIgnoreAddon, Icons.Ignore, () => Ignore(addon)));
        return card;
    }

    private Node ConflictBatchView(ConflictBatchViewModel batch)
    {
        var bar = Box("fa-inline", ActionButton(Texts.ConflictBatchCheck, () => Run(batch.CheckAllAsync),
            !batch.Running, true), Combo(Texts.ConflictCompareCompareContent, batch.Filters, batch.Filter, i => batch.Filter = i));
        if (batch.Running)
        {
            bar.Children.Add(T(batch.Progress));
            bar.Children.Add(ActionButton(Texts.Cancel, batch.Cancel));
        }
        return batch.Summary == null ? bar : Box("fa-stack", bar, T(batch.Summary, "fa-tool-muted"));
    }

    private Node ConflictComparisonView(Row row)
    {
        var file = row.File;
        string path = file?.File ?? row.Path!;
        var panel = Box("fa-tool-row");
        if (file != null)
        {
            void Open() { file.Expanded = !file.Expanded; Rebuild(); }
            panel = ActionRow(false, Open, Branch(path, file.Expanded, Open));
        }
        var info = Box("fa-stack fa-grow");
        if (row.Owner != null) info.Children.Add(Clip(Path.GetFileName(path)));
        info.Children.Add(Tip(path, Clip(path, row.Owner != null)));
        panel.Children.Add(info);
        if (file?.Busy == true) panel.Children.Add(T(Texts.ConflictCompareComparing));
        else if (file?.Verdict != null)
        {
            var verdict = Box("fa-stack", T(file.Verdict, file.IsIdentical ? "fa-tool-ok"
                : file.IsDifferent ? "fa-tool-warning" : "fa-tool-error"));
            if (file.MetadataOnly) verdict.Children.Add(T(Texts.ConflictCompareMetadata, "fa-tool-muted"));
            panel.Children.Add(verdict);
        }
        if (row.Kind != Kind.Remove)
            panel.Children.Add(ActionButton(Texts.ConflictIgnoreGlobal, () => IgnoreGlobal(path)));
        if (row.Owner is { } addon)
        {
            bool remove = row.Kind == Kind.Remove;
            panel.Children.Add(ActionButton(remove ? Texts.Remove : Texts.ConflictIgnoreOnly, () =>
                ConflictEdit(() =>
                {
                    if (!addon.IsValid) return;
                    if (remove) addon.RemoveConflictIgnoringFile(path);
                    else addon.AddConflictIgnoringFile(path);
                })));
        }
        return panel;
    }

    private Node Pair(ConflictFile file)
    {
        var pair = Box("fa-stack");
        if (file.ShowSelectors)
        {
            pair.Children.Add(Box("fa-inline", T(Texts.ConflictDiffLeft),
                Combo(Texts.ConflictDiffLeft, file.DiffNames, file.LeftIndex, i => { file.LeftIndex = i; Rebuild(); }),
                T(Texts.ConflictDiffRight),
                Combo(Texts.ConflictDiffRight, file.DiffNames, file.RightIndex, i => { file.RightIndex = i; Rebuild(); })));
        }
        else if (file.Diff is { } diff)
            pair.Children.Add(Box("fa-inline", T(diff.LeftName, "fa-tool-clipped fa-grow"),
                T(diff.RightName, "fa-tool-clipped fa-grow")));
        if (file.DiffMessage != null) pair.Children.Add(T(file.DiffMessage));
        return pair;
    }

    private static Node ConflictTextDiffView(ConflictTextLine line)
    {
        static Node Cell(ConflictTextCell cell)
        {
            string css = cell.Kind switch
            {
                ConflictLineKind.Added => "fa-tool-ok", ConflictLineKind.Removed => "fa-tool-error",
                ConflictLineKind.Changed => "fa-tool-warning", ConflictLineKind.Empty => "fa-diff-empty",
                _ => ""
            };
            return Box("fa-inline fa-grow " + css, T(cell.Number?.ToString(), "fa-tool-muted"),
                Box("fa-grow fa-tool-scroll", T(cell.Text, "fa-selectable fa-value")));
        }
        return Box("fa-inline fa-diff-line", Cell(line.Left), Cell(line.Right));
    }

    private Node Section(Row row)
    {
        string title = row.Kind switch
        {
            Kind.Peers => Texts.ConflictingAddons, Kind.Files => Texts.ConflictingFiles, _ => Texts.ConflictIgnoringFiles
        };
        var line = ActionRow(false, () => Expand(row, true), Branch(title, !_collapsed.Contains(row.Key),
            () => Expand(row, true)), T(title, "fa-grow"));
        var owner = row.Owner!;
        if (row.Kind == Kind.Files) line.Children.Add(ActionButton(Texts.IgnoreAll, () => Run(() => ChangeAll(owner, false))));
        if (row.Kind == Kind.Legacy && owner.IsValid && owner.ConflictIgnoringFiles.Count != 0)
            line.Children.Add(ActionButton(Texts.RemoveAll, () => Run(() => ChangeAll(owner, true))));
        return line;
    }

    private Node Render(Row row) => row.Kind switch
    {
        Kind.Mod or Kind.Peer => ConflictModCard(row),
        Kind.Participant => Participants(row),
        Kind.Peers or Kind.Files or Kind.Legacy => Section(row),
        Kind.Batch => ConflictBatchView(_local[row.Owner!]),
        Kind.File or Kind.Shared or Kind.Remove => ConflictComparisonView(row),
        Kind.Detail when row.File!.Details.ElementAtOrDefault(row.Index) is { } d =>
            Box("fa-tool-row", T(d.Name, "fa-grow"), T(d.Badge, "fa-tool-badge")),
        Kind.Pair => Pair(row.File!),
        Kind.Diff when row.File!.Diff?.Lines.ElementAtOrDefault(row.Index) is { } line => ConflictTextDiffView(line),
        _ => T(Texts.Empty, "fa-tool-muted")
    };

    protected override Node Build()
    {
        var actions = Box("fa-inline");
        if (Refreshing) actions.Children.Add(BusyIndicator(Texts.RefreshingHint));
        actions.Children.Add(ActionButton(Texts.Refresh, Scan, !Refreshing));
        actions.Children.Add(ActionButton(Texts.ConflictIgnoreManager, openIgnoreManager));
        var panel = WindowBody(ToolWindowHeader(Icons.Conflict, Texts.VpkConflictList, Texts.ToolHelpVpkConflictList,
            action: actions), Box("fa-tool-card", Box("fa-inline",
                Tabs([Texts.ConflictingAddons, Texts.ConflictingFiles], _tab, i => { _tab = i; Rebuild(); }),
                Box("fa-grow"), Combo(Texts.ConflictIgnoreAll, Types, _category, i => Filter(_search, i))),
                Box("fa-inline", SearchBox(Texts.ConflictIgnoreFind, _search, s => Filter(s, _category)))));
        if (_disabled.FirstOrDefault(n => n.IsValid && !n.IsEnabled) is { } disabled)
            panel.Children.Add(Box("fa-inline", Clip(disabled.Name), ActionButton(Texts.Enable, Enable)));
        if (_tab == 1) panel.Children.Add(ConflictBatchView(Batch));
        panel.Children.Add(_rows.Length == 0 ? Empty(Icons.Conflict, Texts.ToolEmptyVpkConflictList)
            : (_list ??= new(r => r.Key, Render, 68)).View(_rows));
        return panel;
    }
}
