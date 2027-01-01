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

internal sealed partial class AddonProblemListWindow(LibraryTools tools, Action check) : LibraryToolWindow(tools)
{
    private sealed record ProblemRow(Type? Group, AddonNode? Node, int Count, string Description);
    private static readonly ObjectExplanationManager Explanations = ProductionText.Explanations;
    private readonly HashSet<Type> _expanded = [];
    private ProblemRow[] _rows = [];
    private ToolList<ProblemRow>? _list;
    private int _queued, _tab;
    internal bool Checking => Library.CheckTask != null;

    protected override void OnMount()
    {
        base.OnMount();
        Library.PropertyChanged += OnChanged;
        Library.ProblemProduced += Produced;
        State.Changed += Rebuild;
        Rebuild();
    }

    protected override void Cleanup()
    {
        Library.PropertyChanged -= OnChanged;
        Library.ProblemProduced -= Produced;
        State.Changed -= Rebuild;
    }

    private void Produced(AddonProblem _) => QueueUpdate();

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AddonRoot.ProblemCount) or nameof(AddonRoot.CheckTask)) QueueUpdate();
    }

    private void QueueUpdate()
    {
        if (Interlocked.Exchange(ref _queued, 1) == 0)
            Post(() => { Interlocked.Exchange(ref _queued, 0); Rebuild(); });
    }

    private void Rebuild()
    {
        if (!Live) return;
        var problems = Library.GetDescendants().Where(n => n.IsValid)
            .SelectMany(n => n.Problems.ToArray()).Where(p => p.IsValid && p is not AddonChildrenProblem);
        var rows = new List<ProblemRow>();
        void AddNodes(Type? group, IEnumerable<AddonProblem> items)
        {
            foreach (var byNode in items.GroupBy(p => p.Addon))
                rows.Add(new(group, byNode.Key, byNode.Count(), string.Join(" · ",
                    byNode.Select(p => Explanations.Get(p)).Distinct())));
        }
        if (_tab == 1) AddNodes(null, problems);
        else foreach (var group in problems.GroupBy(p => p.GetType()))
        {
            rows.Add(new(group.Key, null, group.Select(p => p.Addon).Distinct().Count(),
                AddonProblemTypeExplanations.Get(group.Key)));
            if (_expanded.Contains(group.Key)) AddNodes(group.Key, group);
        }
        _rows = rows.ToArray();
        Refresh();
    }

    private Node Row(ProblemRow row)
    {
        if (row.Node is not { } addon)
        {
            var type = row.Group!;
            void Expand()
            {
                if (!_expanded.Add(type)) _expanded.Remove(type);
                Rebuild();
            }
            return ActionRow(false, Expand, Branch(row.Description, _expanded.Contains(type), Expand),
                T($"({row.Count})"), T(row.Description, "fa-value fa-selectable fa-grow"));
        }

        if (!addon.IsValid) return Box("fa-tool-row", Icons.Make(Icons.Warning, 16), T(Texts.MissingAddon),
            T($"(ID: {addon.Id})", "fa-selectable"));
        return ActionRow(false, () => Locate(addon), AddonNodeEnableButton.Create(addon, State.Dark, node =>
        {
            Toggle(node);
            Rebuild();
        }), Thumbnail(addon), Box("fa-grow fa-stack", Clip(addon.Name),
            Tip(row.Description, Clip(row.Description, true))));
    }

    protected override Node Build()
    {
        bool any = Library.ProblemCount != 0;
        var actions = Box("fa-inline", Box(any ? "fa-inline fa-tool-warning" : "fa-inline fa-tool-ok",
            Icons.Make(any ? Icons.Warning : Icons.Checkmark, 16),
            T(any ? Texts.ProblemsFoundWithCount.FormatNoThrow(Library.ProblemCount) : Texts.NoProblemFound, "")));
        if (Checking) actions.Children.Add(BusyIndicator(Texts.Checking));
        actions.Children.Add(ActionButton(Texts.Check, check));
        return WindowBody(ToolWindowHeader(Icons.Warning, Texts.ProblemList, Texts.ToolHelpProblemList, action: actions),
            Box("fa-tool-card", Tabs([Texts.Problems, Texts.ProblematicAddons], _tab, i => { _tab = i; Rebuild(); })),
            _rows.Length == 0 ? Empty(Icons.CheckCircle, Texts.ToolEmptyProblemList)
                : (_list ??= new(r => (r.Group, r.Node?.Id), Row, 62)).View(_rows));
    }
}
