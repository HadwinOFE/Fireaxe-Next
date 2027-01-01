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

internal sealed partial class FileNameFixerWindow(LibraryTools tools) : LibraryToolWindow(tools)
{
    internal sealed class Item(string path, string target)
    {
        internal string FilePath => path;
        internal string NewFilePath = target;
        internal bool Fixed;
        internal Exception? Error;
    }
    private ToolList<Item>? _list;
    internal Item[] Items { get; private set; } = [];

    protected override void OnMount()
    {
        base.OnMount();
        var marker = Path.Join(Library.DirectoryPath, ".fireaxe-spike");
        Items = Library.EnumerateUserFileSystemEntries()
            .Where(p => !p.Equals(marker, StringComparison.OrdinalIgnoreCase))
            .Where(p => !p.StartsWith(Tools.Session.DefaultGamePath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            .Select(p => (Path: p, Name: Path.GetFileNameWithoutExtension(p)))
            .Select(pair => (pair.Path, pair.Name, NewName: AddonNode.SanitizeName(pair.Name)))
            .Where(entry => entry.Name != entry.NewName)
            .Select(entry => new Item(entry.Path, Path.Join(Path.GetDirectoryName(entry.Path),
                entry.NewName + Path.GetExtension(entry.Path)))).ToArray();
    }

    internal void FixAll()
    {
        if (!Live) return;
        foreach (var item in Items.Where(i => !i.Fixed).OrderByDescending(i => i.FilePath.Length))
        {
            item.Error = null;
            try
            {
                var path = Tools.Session.CheckLibraryFile(item.FilePath);
                item.NewFilePath = FileSystemUtils.GetUniquePath(item.NewFilePath);
                FileSystemUtils.Move(path, item.NewFilePath);
                item.Fixed = true;
            }
            catch (Exception ex) { item.Error = ex; }
        }
        Refresh();
    }

    private Node Row(Item item)
    {
        var preview = $"{Path.GetRelativePath(Library.DirectoryPath, item.FilePath)} -> {Path.GetRelativePath(Library.DirectoryPath, item.NewFilePath)}";
        var row = Box("fa-tool-row", Box("fa-grow", Tip(preview, Clip(preview))));
        if (item.Fixed) row.Children.Add(T(Texts.Fixed, "fa-tool-ok"));
        if (item.Error != null) row.Children.Add(Tip(item.Error.Message, T(Texts.FailedToFix, "fa-tool-error")));
        return row;
    }

    protected override Node Build() => WindowBody(ToolWindowHeader(Icons.Edit, Texts.FileNameFixer, Texts.ToolHelpFileNameFixer,
        action: ActionButton(Texts.Fix, FixAll, Items.Any(i => !i.Fixed), true)),
        Items.Length == 0 ? Empty(Icons.CheckCircle, Texts.ToolEmptyFileNameFixer)
            : (_list ??= new(i => i.FilePath, Row, 46)).View(Items.ToArray()));
}

internal sealed partial class AddonNameAutoSetterWindow(LibraryTools tools) : LibraryToolWindow(tools)
{
    internal sealed class Job(AddonNode node, object? setting, CancellationToken token) : IDisposable
    {
        internal readonly CancellationTokenSource Work = CancellationTokenSource.CreateLinkedTokenSource(token);
        internal AddonNode Node => node;
        internal object? Setting => setting;
        internal bool Selected = true, Running, Failed, Applied;
        internal string? Target, Error;
        internal bool CanApply => !Running && !Failed && !Applied && !string.IsNullOrEmpty(Target)
            && Node.IsValid && !Node.IsPendingDeletion;
        public void Dispose() { Work.Cancel(); Work.Dispose(); }
    }

    private ToolList<AddonNode>? _targetsList;
    private ToolList<Job>? _list;
    private readonly HashSet<AddonNode> _targets = [];
    private readonly SemaphoreSlim _workers = new(4);
    internal readonly List<Job> Jobs = [];
    internal bool ForceWorkshop { get; set; }
    internal void AddTargets(IEnumerable<AddonNode> nodes)
    {
        _targets.UnionWith(nodes.Where(n => n.Root == Library && n.IsValid && !n.IsPendingDeletion));
        Refresh();
    }

    internal async Task StartAsync()
    {
        var existing = Jobs.Select(job => job.Node).ToHashSet();
        var added = _targets.Where(n => n.IsValid).SelectMany(n => n.GetSelfAndDescendants())
            .Where(n => n.CanGetSuggestedName && !n.IsPendingDeletion && existing.Add(n))
            .Select(n => new Job(n, ForceWorkshop && n is WorkshopVpkAddon ? WorkshopVpkAddon.ForceUseWorkshopTitle : null, Lifetime))
            .ToArray();
        if (added.Length == 0) { await Dialogs.ShowMessageAsync(Texts.AddonNameAutoSetter, Texts.NoItemsToStart, Lifetime); return; }
        Jobs.AddRange(added);
        await Task.WhenAll(added.Select(ResolveAsync));
        Refresh();
    }

    private async Task ResolveAsync(Job job)
    {
        if (job.Running || !job.Node.IsValid) return;
        job.Running = true;
        job.Error = null;
        job.Applied = job.Failed = false;
        var token = job.Work.Token;
        try
        {
            await _workers.WaitAsync(token);
            try
            {
                job.Target = await job.Node.TryGetSuggestedNameAsync(job.Setting, token);
                job.Failed = job.Target == null;
            }
            finally { _workers.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            job.Failed = true;
            job.Error = ObjectExplanationManager.Default.Get(ex, ExceptionExplanationScene.Notice);
        }
        finally { job.Running = false; Post(Refresh); }
    }

    internal int Apply(IEnumerable<Job> jobs)
    {
        int failed = 0;
        Persist(() =>
        {
            foreach (var job in jobs.Where(j => j.Selected && !j.Applied))
            {
                if (!job.CanApply) { failed++; continue; }
                try { job.Node.Name = job.Target!; job.Applied = true; job.Error = null; }
                catch (Exception ex)
                {
                    failed++;
                    job.Error = ObjectExplanationManager.Default.Get(ex, ExceptionExplanationScene.Input);
                }
            }
        });
        return failed;
    }

    private void Clear()
    {
        foreach (var job in Jobs) job.Dispose();
        Jobs.Clear();
        Refresh();
    }
    protected override void Cleanup() => Clear();

    private Node Target(AddonNode n) => Box("fa-tool-row", Thumbnail(n), Caption(n.Name, n.NodePath),
        ActionButton(Texts.Remove, () => { _targets.Remove(n); Refresh(); }));

    private Node Row(Job job)
    {
        var line = Box("fa-inline", Check(job.Node.Name, job.Selected, b => { job.Selected = b; Refresh(); }),
            Thumbnail(job.Node), Box("fa-grow", Clip(job.Node.NodePath, true)));
        var row = Box("fa-stack fa-grow", line);
        if (job.Running) row.Children.Add(BusyIndicator(Texts.GettingName));
        else if (job.Failed) row.Children.Add(T(Texts.FailedToGetName, "fa-tool-error"));
        else row.Children.Add(new Input { Class = "fa-inline-input", AriaLabel = job.Node.Name, Value = job.Target ?? "",
            OnInput = e => { job.Target = e.Value; job.Applied = false; Refresh(); } });
        if (job.Error != null) row.Children.Add(T(job.Error, "fa-tool-error"));
        return Box("fa-tool-row", row, ActionButton(Texts.Remove, () => { Jobs.Remove(job); job.Dispose(); Refresh(); }),
            ActionButton(Texts.Apply, () => Apply([job]), job.Selected && job.CanApply));
    }

    protected override Node Build()
    {
        var actions = Box("fa-wrap", ActionButton(Texts.Start, () => Run(StartAsync), _targets.Count != 0, true),
            ActionButton(Texts.Retry, () => Run(() => Task.WhenAll(Jobs.ToArray().Select(ResolveAsync))), Jobs.Count > 0),
            ActionButton(Texts.RemoveAll, Clear, Jobs.Count > 0),
            ActionButton(Texts.ApplyAll, () => Run(async () =>
            {
                int errors = Apply(Jobs);
                if (errors > 0) await Dialogs.ShowMessageAsync(Texts.Error, Texts.FailedToApplyNameWithCount.FormatNoThrow(errors), Lifetime);
            }), Jobs.Count > 0));
        return WindowBody(ToolWindowHeader(Icons.Wand, Texts.AddonNameAutoSetter, Texts.ToolHelpAddonNameAutoSetter,
            action: actions), Box("fa-inline", Check(Texts.ForceUseWorkshopTitle, ForceWorkshop, b => { ForceWorkshop = b; Refresh(); }),
            T(Texts.Targets), ActionButton(Texts.Add, () => Run(async () =>
            {
                if (await PickMany(Texts.AddTargets) is { } picked) AddTargets(picked);
            }))),
            _targets.Count == 0 ? T(Texts.Empty) : (_targetsList ??= new(n => n.Id, Target, 56)).View(_targets.ToArray(), "fa-tool-log"),
            Jobs.Count == 0 ? Empty(Icons.Wand, Texts.ToolEmptyAddonNameAutoSetter) :
                (_list ??= new(j => j.Node.Id, Row, 128)).View(Jobs.ToArray()));
    }
}
