using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FireAxe.Resources;
using ReactiveUI;
using static FireAxe.ViewModels.VpkResourceUsageRow;

namespace FireAxe.ViewModels;

public sealed class VpkDuplicateFinderViewModel(AddonRoot root) : ViewModelBase, IDisposable
{
    public AddonRoot Root { get; } = root;
    private CancellationTokenSource? _scan;
    private bool _disposed;
    private DuplicateGroupModel[] _all = [];

    public bool Busy { get; private set => this.RaiseAndSetIfChanged(ref field, value); }
    public bool HasReport { get; private set => this.RaiseAndSetIfChanged(ref field, value); }
    public string StartText { get; private set => this.RaiseAndSetIfChanged(ref field, value); } = Texts.VpkDuplicateStart;
    public string? Summary { get; private set => this.RaiseAndSetIfChanged(ref field, value); }
    public string? Prompt { get; private set => this.RaiseAndSetIfChanged(ref field, value); } = Texts.VpkDuplicateIdle;
    public string? Stage { get; private set => this.RaiseAndSetIfChanged(ref field, value); }
    public double Fraction { get; private set => this.RaiseAndSetIfChanged(ref field, value); }
    public VpkDuplicateReport? Report { get; private set; }
    public DuplicateGroupModel[] Groups { get; private set => this.RaiseAndSetIfChanged(ref field, value); } = [];
    public string Search
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            Filter();
        }
    } = "";

    private void Filter()
    {
        if (Report == null) return;
        var query = Search?.Trim() ?? "";
        bool Match(string? text) => text?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
        Groups = query.Length == 0 ? _all : _all.Where(g => Match(g.Hash) || g.Mods.Any(m =>
            Match(m.Item.Name) || Match(m.Item.NodePath) || Match(m.Item.FilePath))).ToArray();
        Prompt = Groups.Length > 0 ? null : _all.Length > 0 ? Texts.VpkDuplicateNoMatch
            : Report.WasCancelled ? null : Texts.VpkDuplicateEmpty;
    }

    public async Task StartAsync()
    {
        if (_disposed || Busy || !Root.IsValid) return;
        using var scan = new CancellationTokenSource();
        _scan = scan;
        Busy = true;
        HasReport = false;
        Report = null;
        _all = Groups = [];
        Prompt = Summary = null;
        Stage = string.Format(Texts.VpkDuplicateSizing, 0, 0);
        Fraction = 0;
        try
        {
            var progress = new Progress<VpkDuplicateScanProgress>(p =>
            {
                if (_scan != scan || scan.IsCancellationRequested) return;
                bool sizing = p.Phase == VpkDuplicatePhase.Sizing;
                Fraction = !sizing && p.TotalCandidateBytes > 0 ? (double)p.BytesHashed / p.TotalCandidateBytes
                    : (double)p.ProcessedFiles / Math.Max(1, p.TotalCandidateFiles);
                Stage = (sizing ? string.Format(Texts.VpkDuplicateSizing, p.ProcessedFiles, p.TotalCandidateFiles)
                    : string.Format(Texts.VpkDuplicateHashing, p.ProcessedFiles, p.TotalCandidateFiles,
                        Size(p.BytesHashed), Size(p.TotalCandidateBytes))) + " · " + p.CurrentFileName;
            });
            var report = await VpkDuplicateFinder.ScanAsync(Root, progress, scan.Token);
            if (_disposed || !Root.IsValid) return;
            Report = report;
            _all = report.Groups.Select(g => new DuplicateGroupModel(Root, g)).ToArray();
            Summary = (report.WasCancelled ? Texts.VpkDuplicateCancelled + " · " : "") +
                string.Format(Texts.VpkDuplicateSummary, report.DuplicateGroupCount, report.DuplicateFileCount,
                    Size(report.ReclaimableBytes)) + (report.SkippedFiles.Length > 0
                    ? " · " + string.Format(Texts.VpkDuplicateSkipped, report.SkippedFiles.Length) : "");
            Filter();
            StartText = Texts.VpkDuplicateRestart;
            HasReport = true;
        }
        finally
        {
            _scan = null;
            Busy = false;
        }
    }

    public void Cancel() => _scan?.Cancel();

    public void Dispose()
    {
        _disposed = true;
        Cancel();
    }

    public sealed class DuplicateGroupModel(AddonRoot root, VpkDuplicateGroup group)
    {
        public string Header { get; } = string.Format(Texts.VpkDuplicateGroup, group.Items.Length,
            Size(group.FileSize), Size(group.ReclaimableBytes));
        public string Hash { get; } = group.Sha256;
        public string Prefix => "SHA-256 " + Hash[..12] + "…";
        public DuplicateModModel[] Mods { get; } = group.Items.SelectMany(f => f.Addons)
            .Select(a => new DuplicateModModel(root, a)).ToArray();
    }

    public sealed class DuplicateModModel(AddonRoot root, VpkDuplicateTarget item)
    {
        public VpkDuplicateTarget Item => item;
        public string Status => item.IsEnabledInHierarchy ? Texts.ConflictModEnabled : Texts.ConflictModDisabled;
        public AddonNodeSimpleViewModel? Preview => field ??= root.TryGetNodeById(item.AddonId, out var node)
            ? new CompactAddonPreviewViewModel(node) : null;

        public bool CanReveal => File.Exists(Item.FilePath);

        public void RevealInExplorer()
        {
            if (File.Exists(Item.FilePath)) Utils.ShowInFileExplorer(Item.FilePath);
        }

        public void Jump()
        {
            if (root.IsValid && root.TryGetNodeById(item.AddonId, out var node) && node.IsValid)
                MessageBus.Current.SendMessage(new AddonNodeJumpMessage(node));
        }
    }
}
