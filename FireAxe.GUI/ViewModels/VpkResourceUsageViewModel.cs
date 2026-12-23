using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FireAxe.Resources;
using ReactiveUI;
using static FireAxe.ViewModels.VpkResourceUsageRow;

namespace FireAxe.ViewModels;

public sealed class VpkResourceUsageViewModel(AddonRoot root) : ViewModelBase, IDisposable
{
    private CancellationTokenSource? _scan;
    private bool _closed;
    private VpkResourceUsageRow[] _all = [];
    public AddonRoot Root => root;
    public string[] Scopes { get; } = Texts.UsageScopes.Split(';');
    public string[] Filters { get; } = Texts.UsageFilters.Split(';');
    public string[] Sorts { get; } = Texts.UsageSorts.Split(';');
    public int Scope
    {
        get;
        set
        {
            if (value < 0 || value == field) return;
            this.RaiseAndSetIfChanged(ref field, value);
            _ = Scan();
        }
    }
    public int Filter { get; set { this.RaiseAndSetIfChanged(ref field, value); Apply(); } }
    public int Sort { get; set { this.RaiseAndSetIfChanged(ref field, value); Apply(); } }
    public string? Search { get; set { this.RaiseAndSetIfChanged(ref field, value); Apply(); } }
    public bool ShowEmpty => !Busy && Rows.Length == 0;
    public bool Busy
    {
        get;
        private set
        {
            if (field == value) return;
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(ShowEmpty));
        }
    }
    public bool Stale { get; private set => this.RaiseAndSetIfChanged(ref field, value); }
    public double Percent { get; private set => this.RaiseAndSetIfChanged(ref field, value); }
    public string Summary { get; private set => this.RaiseAndSetIfChanged(ref field, value); } = "";
    public VpkResourceUsageRow[] Rows
    {
        get;
        private set
        {
            if (field == value) return;
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(ShowEmpty));
        }
    } = [];
    public VpkResourceUsageRow? Selected { get; set => this.RaiseAndSetIfChanged(ref field, value); }

    public void Cancel() => _scan?.Cancel();

    public async Task Scan()
    {
        if (_closed) return;
        Cancel();
        using var scan = _scan = new CancellationTokenSource();
        Busy = true;
        Stale = false;
        Percent = 0;
        Clear();
        try
        {
            var targets = VpkResourceAnalyzer.Snapshot(root, (VpkResourceScope)Scope);
            var progress = new Progress<VpkResourceScanProgress>(p =>
            {
                if (_scan == scan) Percent = Math.Max(Percent, 100d * p.Completed / p.Total);
            });
            var usage = await VpkResourceAnalyzer.ScanAsync(targets, progress, scan.Token);
            if (scan.IsCancellationRequested) return;
            _all = targets.Select((t, i) => (t, i)).Where(x => x.t.Addon.IsValid && !x.t.Addon.IsPendingDeletion)
                .Select(x => new VpkResourceUsageRow(x.t, usage[x.i])).ToArray();
            Summary = string.Format(Texts.UsageSummary, _all.Length, Size(usage.Sum(u => (double)u.DiskSizeBytes)),
                Size(usage.Sum(u => (double)u.TotalEstimatedVramBytes)),
                Size(usage.Where(u => !u.IsMapAddon).Sum(u => (double)u.TotalEstimatedVramBytes)),
                usage.Sum(u => (double)u.TotalLod0Triangles), _all.Count(r => r.Warning));
            Apply();
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested) { }
        finally
        {
            if (_scan == scan)
            {
                _scan = null;
                Busy = false;
            }
        }
    }

    private void Apply()
    {
        var current = Selected;
        var query = Search?.Trim() ?? "";
        Rows = _all.Where(r => (Filter switch
            {
                1 => !r.Usage.IsMapAddon, 2 => r.Usage.IsMapAddon, 3 => r.Warning, _ => true
            }) && r.FullName.Contains(query, StringComparison.CurrentCultureIgnoreCase))
            .OrderByDescending(r => Sort switch
            {
                1 => r.Usage.TotalLod0Triangles, 2 => r.Usage.MaxModelTriangles,
                3 => r.Usage.TotalLod0Vertices, 4 => r.Usage.DiskSizeBytes,
                5 => r.Usage.FileCount, _ => r.Usage.TotalEstimatedVramBytes
            }).ThenBy(r => r.FullName).ToArray();
        Selected = current != null && Rows.Contains(current) ? current : Rows.FirstOrDefault();
    }

    public void Toggle()
    {
        if (Selected is not { } row || !row.Target.Addon.IsValid || row.Target.Addon.IsPendingDeletion) return;
        var enabled = VpkResourceAnalyzer.Snapshot(root, VpkResourceScope.All)
            .FirstOrDefault(t => t.Addon == row.Target.Addon)?.Entries ?? [];
        if (enabled.Length > 0) row.Restore = enabled;
        foreach (var node in row.Restore)
        {
            if (!node.IsValid || node.IsPendingDeletion ||
                node is RefAddonNode reference && reference.ActualSourceAddon != row.Target.Addon) continue;
            if (enabled.Length == 0)
                for (var group = node.Group; group != null; group = group.Group)
                    group.IsEnabled = true;
            node.IsEnabled = enabled.Length == 0;
        }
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

public sealed record UsageBar(string Label, double Percent);

public sealed class VpkResourceUsageRow(VpkResourceTarget target, VpkResourceUsage usage) : ViewModelBase
{
    public VpkResourceTarget Target => target;
    public VpkResourceUsage Usage => usage;
    public string Name { get; } = target.Addon.Name;
    public string? Group { get; } = target.Addon.Group?.NodePath;
    public string FullName { get; } = target.Addon.NodePath;
    public AddonNodeSimpleViewModel Preview => field ??= new CompactAddonPreviewViewModel(target.Addon);
    internal AddonNode[] Restore = target.Entries.Length > 0 ? target.Entries : [target.Addon];
    public bool Active
    {
        get;
        internal set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(ActionText));
        }
    } = target.Entries.Length > 0;
    public string ActionText => Active ? Texts.Disable : Texts.Enable;
    public bool Warning => usage.Risk != VpkResourceRiskLevel.Normal;
    public bool High => usage.Risk == VpkResourceRiskLevel.High;
    public string Risk => Texts.UsageRisk.Split(';')[(int)usage.Risk];
    public static string Size(double bytes) => bytes >= 1048576 ? $"{bytes / 1048576:N1} MiB" :
        bytes >= 1024 ? $"{bytes / 1024:N1} KiB" : $"{bytes:N0} B";
    public string Metrics => usage.Failed ? Texts.UsageFailed : string.Format(Texts.UsageMetrics,
        Size(usage.DiskSizeBytes), Size(usage.TotalEstimatedVramBytes), usage.TotalLod0Triangles,
        usage.TotalLod0Vertices, usage.MaxBoneCount);
    public string Breakdown => string.Format(Texts.UsageBreakdown, usage.FileCount);
    public string Stats => string.Format(Texts.UsageStats, usage.TextureCount, usage.HighResTextureCount,
        usage.UncompressedTextureCount, usage.AnimatedTextureCount, usage.ModelCount);
    public UsageBar[] Bars
    {
        get
        {
            var titles = Texts.UsageCategories.Split(';');
            double total = Math.Max(1, usage.Assets.Sum(a => a.Bytes));
            return usage.Assets.Select((a, i) => new UsageBar($"{titles[i]} ({a.Count})   {Size(a.Bytes)}",
                100 * a.Bytes / total)).ToArray();
        }
    }
    public string[] Textures => usage.TopTextures.Select(t =>
        $"{t.Path}\n{t.Width}×{t.Height} · {t.Format} · {string.Format(Texts.UsageFrames, t.Frames)} · {Size(t.Bytes)}").ToArray();
    public string[] Models => usage.TopModels.Select(m =>
        $"{m.Path}\n{string.Format(Texts.UsageModel, m.Triangles, m.Vertices, m.Bones)}").ToArray();
    public string Details => string.Join("\n", new[] { FullName, Risk, Metrics, Stats, Breakdown }
        .Concat(Bars.Select(b => b.Label)).Append(Texts.UsageTextures).Concat(Textures).Append(Texts.UsageModels).Concat(Models));
    public void Jump()
    {
        if (target.Addon.IsValid) MessageBus.Current.SendMessage(new AddonNodeJumpMessage(target.Addon));
    }
}
