// Production scope, tag, leaderboard and summary logic with AwAUI invalidation.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FireAxe.Resources;
using FireAxe.ViewModels;

namespace FireAxe.AwAUIApp.Services;

internal sealed class UsageTagFilterItem(
    string label,
    string displayName,
    string? tag,
    bool untaggedOnly,
    Action onChanged)
{
    private bool _isSelected;
    public string Label { get; } = label;
    public string DisplayName { get; } = displayName;
    public string? Tag { get; } = tag;
    public bool UntaggedOnly { get; } = untaggedOnly;
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            onChanged();
        }
    }

    internal void SetSelectedSilently(bool value)
    {
        if (_isSelected == value) return;
        _isSelected = value;
    }
}

internal sealed record UsageAssetLegendItem(string Label, int CategoryIndex, bool Empty);

internal sealed class VpkResourceUsageViewModel(AddonRoot root) : IDisposable
{
    private CancellationTokenSource? _scan;
    private bool _closed;
    private VpkResourceUsageRow[] _all = [];
    public AddonRoot Root => root;
    public string[] Scopes => Texts.UsageScopes.Split(';');
    public string[] Filters => Texts.UsageFilters.Split(';');
    public string[] Sorts => Texts.UsageSorts.Split(';');
    public int Scope { get; private set; }

    public Task ChangeScope(int value)
    {
        if (value < 0 || value == Scope) return Task.CompletedTask;
        Scope = value;
        return Scan();
    }
    public event Action? Changed;
    public int Filter
    {
        get;
        set
        {
            if (value == field) return;
            field = value;
            Apply();
        }
    }
    public int Sort
    {
        get;
        set
        {
            if (value == field) return;
            field = value;
            Apply();
        }
    }
    public string? Search
    {
        get;
        set
        {
            if (value == field) return;
            field = value;
            Apply();
        }
    }
    public string[] TagMatchModes => Texts.UsageTagMatchModes.Split(';');
    public int TagMatchMode
    {
        get;
        set
        {
            if (value < 0 || value == field) return;
            field = value;
            Apply();
        }
    }
    public UsageTagFilterItem[] TagFilterItems { get; private set; } = [];
    public bool HasTagOptions => TagFilterItems.Length > 0;
    public bool HasSelectedTags => TagFilterItems.Any(t => t.IsSelected);
    public string TagFilterButtonText
    {
        get
        {
            var selected = TagFilterItems.Where(t => t.IsSelected).ToArray();
            return selected.Length switch
            {
                0 => Texts.UsageTagAll,
                1 => string.Format(Texts.UsageTagSelectedOne, selected[0].DisplayName),
                _ => string.Format(Texts.UsageTagSelectedCount, selected.Length)
            };
        }
    }
    public bool ShowEmpty => !Busy && Rows.Length == 0;
    public bool Busy { get; private set; }
    public bool Stale { get; private set; }
    public double Percent { get; private set; }
    public string Summary { get; private set; } = "";
    public VpkResourceUsageRow[] Rows { get; private set; } = [];
    public VpkResourceUsageRow? Selected
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;
            value?.ResetExpanded();
            field = value;
        }
    }

    public void Cancel() => _scan?.Cancel();

    public async Task Scan()
    {
        if (_closed) return;
        var previousTags = TagFilterItems
            .Where(t => t.IsSelected && t.Tag != null)
            .Select(t => t.Tag!)
            .ToHashSet(StringComparer.Ordinal);
        bool previousUntagged = TagFilterItems.Any(t => t.IsSelected && t.UntaggedOnly);
        Cancel();
        using var scan = _scan = new CancellationTokenSource();
        Busy = true;
        Stale = false;
        Percent = 0;
        Clear();
        Changed?.Invoke();
        try
        {
            var targets = VpkResourceAnalyzer.Snapshot(root, (VpkResourceScope)Scope);
            var progress = new Progress<VpkResourceScanProgress>(p =>
            {
                if (_scan != scan || scan.IsCancellationRequested) return;
                Percent = Math.Max(Percent, 100d * p.Completed / p.Total);
                Changed?.Invoke();
            });
            var usage = await VpkResourceAnalyzer.ScanAsync(targets, progress, scan.Token);
            if (scan.IsCancellationRequested) return;
            _all = targets.Select((t, i) => (t, i)).Where(x => x.t.Addon.IsValid && !x.t.Addon.IsPendingDeletion)
                .Select(x => new VpkResourceUsageRow(x.t, usage[x.i])).ToArray();
            Summary = string.Format(Texts.UsageSummary, _all.Length,
                VpkResourceUsageRow.Size(usage.Sum(u => (double)u.DiskSizeBytes)),
                VpkResourceUsageRow.Size(usage.Sum(u => (double)u.TotalEstimatedVramBytes)),
                VpkResourceUsageRow.Size(usage.Where(u => !u.IsMapAddon).Sum(u => (double)u.TotalEstimatedVramBytes)),
                usage.Sum(u => (double)u.TotalLod0Triangles), _all.Count(r => r.Warning));
            RebuildTagFilterItems(previousTags, previousUntagged);
            Apply();
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested) { }
        finally
        {
            if (_scan == scan)
            {
                _scan = null;
                Busy = false;
                Changed?.Invoke();
            }
        }
    }

    private void OnTagSelectionChanged()
    {
        Apply();
    }

    public void ClearTagSelection()
    {
        if (!HasSelectedTags) return;
        foreach (var item in TagFilterItems)
            item.SetSelectedSilently(false);
        Apply();
    }

    private void RebuildTagFilterItems(HashSet<string> previousTags, bool previousUntagged)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        int untaggedCount = 0;
        foreach (var row in _all)
        {
            if (row.Tags.Count == 0)
            {
                untaggedCount++;
                continue;
            }
            foreach (var tag in row.Tags)
                counts[tag] = counts.TryGetValue(tag, out int c) ? c + 1 : 1;
        }

        var items = new List<UsageTagFilterItem>(counts.Count + 1);
        if (untaggedCount > 0)
        {
            var untagged = new UsageTagFilterItem(
                string.Format(Texts.UsageTagNone, untaggedCount),
                Texts.UsageTagUntaggedName,
                null,
                true,
                OnTagSelectionChanged);
            untagged.SetSelectedSilently(previousUntagged);
            items.Add(untagged);
        }
        foreach (var tag in counts.Keys.OrderBy(k => k, StringComparer.CurrentCultureIgnoreCase))
        {
            var item = new UsageTagFilterItem(
                string.Format(Texts.UsageTagOption, tag, counts[tag]),
                tag,
                tag,
                false,
                OnTagSelectionChanged);
            item.SetSelectedSilently(previousTags.Contains(tag));
            items.Add(item);
        }

        TagFilterItems = items.ToArray();
    }

    private void Apply()
    {
        var current = Selected;
        var query = Search?.Trim() ?? "";
        var selectedTagItems = TagFilterItems.Where(t => t.IsSelected).ToArray();
        bool hasTagFilter = selectedTagItems.Length > 0;
        bool includeUntagged = selectedTagItems.Any(t => t.UntaggedOnly);
        string[] selectedTags = selectedTagItems.Where(t => t.Tag != null).Select(t => t.Tag!).ToArray();
        Rows = _all.Where(r => (Filter switch
            {
                1 => !r.Usage.IsMapAddon, 2 => r.Usage.IsMapAddon, 3 => r.Warning, _ => true
            })
            && (!hasTagFilter || (TagMatchMode == 0
                ? (includeUntagged && r.Tags.Count == 0) || selectedTags.Any(t => r.Tags.Contains(t))
                : (!includeUntagged || r.Tags.Count == 0) && selectedTags.All(t => r.Tags.Contains(t))))
            && r.FullName.Contains(query, StringComparison.CurrentCultureIgnoreCase))
            .OrderByDescending(r => Sort switch
            {
                0 => r.Usage.Composite.ExactScore,
                1 => r.Usage.TotalEstimatedVramBytes,
                2 => r.Usage.TotalLod0Triangles,
                3 => r.Usage.MaxModelTriangles,
                4 => r.Usage.TotalLod0Vertices,
                5 => r.Usage.DiskSizeBytes,
                6 => r.Usage.FileCount,
                _ => r.Usage.Composite.ExactScore
            }).ThenBy(r => r.FullName).ToArray();
        Selected = current != null && Rows.Contains(current) ? current : Rows.FirstOrDefault();
        Changed?.Invoke();
    }

    public void Toggle()
    {
        if (Selected is not { } row || !row.Target.Addon.IsValid || row.Target.Addon.IsPendingDeletion) return;
        var enabled = VpkResourceAnalyzer.Snapshot(root, VpkResourceScope.All)
            .FirstOrDefault(t => t.Addon == row.Target.Addon)?.Entries ?? [];
        if (enabled.Length > 0) row.Restore = enabled;
        AutoPushCoordinator.Edit(root, () =>
        {
            foreach (var node in row.Restore)
            {
                if (!node.IsValid || node.IsPendingDeletion ||
                    node is RefAddonNode reference && reference.ActualSourceAddon != row.Target.Addon) continue;
                if (enabled.Length == 0)
                    for (var group = node.Group; group != null; group = group.Group)
                        group.IsEnabled = true;
                node.IsEnabled = enabled.Length == 0;
            }
        }, "resource-usage");
        var active = VpkResourceAnalyzer.Snapshot(root, VpkResourceScope.All)
            .Where(t => t.Entries.Length > 0).Select(t => t.Addon).ToHashSet();
        foreach (var item in _all) item.Active = active.Contains(item.Target.Addon);
        Stale = Scope == 0;
    }

    private void Clear()
    {
        Selected = null;
        Rows = _all = [];
        Summary = "";
        TagFilterItems = [];
    }

    public void Dispose()
    {
        _closed = true;
        Cancel();
        _scan = null;
        Busy = false;
        Clear();
    }
}

internal sealed class VpkResourceUsageRow(VpkResourceTarget target, VpkResourceUsage usage)
{
    private const int PreviewLimit = 5;
    private readonly double _totalAssetBytes = Math.Max(0, usage.Assets.Sum(a => (double)a.Bytes));
    private readonly string[] _categoryTitles = Texts.UsageCategories.Split(';');
    private readonly string[] _primaryFactorNames = Texts.UsagePrimaryFactors.Split(';');

    public VpkResourceTarget Target => target;
    public VpkResourceUsage Usage => usage;
    public string Name { get; } = target.Addon.Name;
    public string? Group { get; } = target.Addon.Group?.NodePath;
    public string FullName { get; } = target.Addon.NodePath;
    public HashSet<string> Tags { get; } = new(
        target.Addon.TagsInHierarchy.Concat(target.Entries.SelectMany(e => e.TagsInHierarchy)),
        StringComparer.Ordinal);
    internal AddonNode[] Restore = target.Entries.Length > 0 ? target.Entries : [target.Addon];
    public bool Active { get; internal set; } = target.Entries.Length > 0;
    public string ActionText => Active ? Texts.Disable : Texts.Enable;
    public bool Warning => usage.Risk != VpkResourceRiskLevel.Normal;
    public bool High => usage.Risk == VpkResourceRiskLevel.High;
    public string Risk => Texts.UsageRisk.Split(';')[(int)usage.Risk];
    public int CompositeScore => usage.CompositeScore;
    public string CompositeBadge => string.Format(Texts.UsageScoreBadge, CompositeScore);
    public string PrimaryFactorText => _primaryFactorNames[(int)usage.Composite.PrimaryFactor];
    public string CompositeSummary
    {
        get
        {
            if (usage.Failed) return Texts.UsageFailed;
            var c = usage.Composite;
            return string.Format(Texts.UsageCompositeBreakdown, c.Score, PrimaryFactorText,
                c.VramPoints, c.GeometryPoints, c.DiskPoints, c.BonePoints);
        }
    }
    public static string Size(double bytes) => bytes >= 1048576 ? $"{bytes / 1048576:N1} MiB" :
        bytes >= 1024 ? $"{bytes / 1024:N1} KiB" : $"{bytes:N0} B";
    public string Metrics => usage.Failed ? Texts.UsageFailed : string.Format(Texts.UsageMetrics,
        Size(usage.DiskSizeBytes), Size(usage.TotalEstimatedVramBytes), usage.TotalLod0Triangles,
        usage.TotalLod0Vertices, usage.MaxBoneCount);
    public string Breakdown => string.Format(Texts.UsageBreakdown, usage.FileCount);
    public string Stats => string.Format(Texts.UsageStats, usage.TextureCount, usage.HighResTextureCount,
        usage.UncompressedTextureCount, usage.AnimatedTextureCount, usage.ModelCount);
    public bool HasAnyAssets => _totalAssetBytes > 0;
    public double Ratio(int index) => _totalAssetBytes > 0 ? usage.Assets[index].Bytes / _totalAssetBytes : 0;
    private string FormatLegend(int index)
    {
        var asset = usage.Assets[index];
        double percent = _totalAssetBytes > 0 ? 100d * asset.Bytes / _totalAssetBytes : 0;
        return string.Format(Texts.UsageAssetLegend, _categoryTitles[index], asset.Count, Size(asset.Bytes), percent);
    }
    public UsageAssetLegendItem[] AssetLegend => field ??= Enumerable.Range(0, 6)
        .Select(i => new UsageAssetLegendItem(FormatLegend(i), i, usage.Assets[i].Bytes == 0))
        .ToArray();

    public bool TexturesExpanded { get; private set; }
    public bool ModelsExpanded { get; private set; }
    public bool CanExpandTextures => usage.Textures.Count > PreviewLimit;
    public bool CanExpandModels => usage.Models.Count > PreviewLimit;
    public string TexturesHeader => !CanExpandTextures || TexturesExpanded
        ? string.Format(Texts.UsageTexturesHeaderAll, usage.Textures.Count)
        : string.Format(Texts.UsageTexturesHeader, PreviewLimit, usage.Textures.Count);
    public string ModelsHeader => !CanExpandModels || ModelsExpanded
        ? string.Format(Texts.UsageModelsHeaderAll, usage.Models.Count)
        : string.Format(Texts.UsageModelsHeader, PreviewLimit, usage.Models.Count);
    public string TexturesToggleText => TexturesExpanded
        ? Texts.UsageCollapse
        : string.Format(Texts.UsageExpandAll, usage.Textures.Count);
    public string ModelsToggleText => ModelsExpanded
        ? Texts.UsageCollapse
        : string.Format(Texts.UsageExpandAll, usage.Models.Count);
    public string[] VisibleTextures => (TexturesExpanded ? usage.Textures : usage.TopTextures)
        .Select(t => $"{t.Path}\n{t.Width}×{t.Height} · {t.Format} · {string.Format(Texts.UsageFrames, t.Frames)} · {Size(t.Bytes)}")
        .ToArray();
    public string[] VisibleModels => (ModelsExpanded ? usage.Models : usage.TopModels)
        .Select(m => $"{m.Path}\n{string.Format(Texts.UsageModel, m.Triangles, m.Vertices, m.Bones)}")
        .ToArray();

    public void ToggleTexturesExpanded()
    {
        if (CanExpandTextures) TexturesExpanded = !TexturesExpanded;
    }

    public void ToggleModelsExpanded()
    {
        if (CanExpandModels) ModelsExpanded = !ModelsExpanded;
    }

    public void ResetExpanded()
    {
        TexturesExpanded = false;
        ModelsExpanded = false;
    }

    public string Details => string.Join("\n", new[] { FullName, Risk, CompositeSummary, Metrics, Stats, Breakdown }
        .Concat(AssetLegend.Select(b => b.Label))
        .Append(TexturesHeader).Concat(VisibleTextures)
        .Append(ModelsHeader).Concat(VisibleModels));

}
