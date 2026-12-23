using Avalonia.Threading;
using FireAxe.Resources;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace FireAxe.ViewModels;

public enum DeploymentDecision { Cancel, Push, DisableAndPush }
public sealed record DeploymentLine(string Title, string Detail = "", string Order = "");
public sealed record DeploymentGroup(string Title, DeploymentLine[] Lines, bool Expanded);

public sealed class DeploymentViewModel(AddonRoot root, bool confirm) : ViewModelBase, IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private bool _busy;
    private bool _stale;
    private DeploymentReport? _report;

    public bool Confirm => confirm;
    public bool Busy { get => _busy; private set => this.RaiseAndSetIfChanged(ref _busy, value); }
    public bool Stale { get => _stale; private set => this.RaiseAndSetIfChanged(ref _stale, value); }
    public DeploymentReport? Report { get => _report; private set => this.RaiseAndSetIfChanged(ref _report, value); }
    public DeploymentGroup[] Groups { get; private set; } = [];
    public string Warning { get; private set; } = "";

    public async Task RefreshAsync()
    {
        if (Busy || _lifetime.IsCancellationRequested) return;
        Busy = true;
        Stale = false;
        root.Pushed -= OnPushed;
        root.Pushed += OnPushed;
        try
        {
            var report = await root.InspectDeploymentAsync(_lifetime.Token);
            if (_lifetime.IsCancellationRequested) return;
            Stale |= report.Stale;
            Report = report;
            Groups = GroupItems(report).ToArray();
            var reason = report.AddonListStatus switch
            {
                AddonListReadStatus.Missing => Texts.DeploymentMissing,
                AddonListReadStatus.Blank => Texts.DeploymentBlank,
                AddonListReadStatus.Locked => Texts.DeploymentLocked,
                AddonListReadStatus.Corrupt => Texts.DeploymentCorrupt,
                _ => Texts.DeploymentUnreadable
            };
            Warning = report.Status switch
            {
                DeploymentStatus.Unavailable => Texts.DeploymentUnavailable,
                DeploymentStatus.Partial => $"{Texts.DeploymentPartial} ({reason})",
                _ when report.Items.IsEmpty && report.Diagnostics.IsEmpty => Texts.DeploymentEmpty,
                _ => ""
            };
            this.RaisePropertyChanged(nameof(Groups));
            this.RaisePropertyChanged(nameof(Warning));
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        finally { Busy = false; }
    }

    private static IEnumerable<DeploymentGroup> GroupItems(DeploymentReport report)
    {
        foreach (var group in report.Items.GroupBy(i => i.Change).OrderBy(g => g.Key))
        {
            var title = group.Key switch
            {
                DeploymentChangeKind.ToAdd => Texts.DeploymentToAdd,
                DeploymentChangeKind.ToRemove => Texts.DeploymentToRemove,
                _ => Texts.DeploymentUnchanged
            };
            var lines = group.Select(i =>
            {
                var label = i.Flags.HasFlag(DeploymentItemFlags.WillEnable) ? Texts.DeploymentEnable :
                    i.Flags.HasFlag(DeploymentItemFlags.OrderChanged) ? Texts.DeploymentOrderChanged : "";
                return new DeploymentLine(label == "" ? i.Name : $"{i.Name} · {label}",
                    i.LinkName == null ? i.Target : $"{i.LinkName} → {i.Target}",
                    $"{i.OldIndex?.ToString() ?? "–"} → {i.NewIndex?.ToString() ?? "–"}");
            }).ToArray();
            yield return new($"{title} ({lines.Length})", lines, group.Key != DeploymentChangeKind.Unchanged
                || group.Any(i => i.Flags != DeploymentItemFlags.None));
        }
        foreach (var group in report.Diagnostics.GroupBy(d => d.Kind))
        {
            var title = group.Key switch
            {
                DeploymentDiagnosticKind.BrokenSymlink => Texts.DeploymentBroken,
                DeploymentDiagnosticKind.Duplicate => Texts.DeploymentDuplicate,
                DeploymentDiagnosticKind.LinkWithoutEntry => Texts.DeploymentMissingEntry,
                DeploymentDiagnosticKind.EntryWithoutLink => Texts.DeploymentMissingLink,
                DeploymentDiagnosticKind.InvalidValue => Texts.DeploymentInvalid,
                _ => null
            };
            if (title != null)
                yield return new($"{title} ({group.Count()})", group.Select(d => new DeploymentLine(d.Name)).ToArray(), true);
        }
        if (!report.ManualFiles.IsEmpty)
            yield return new($"{Texts.DeploymentManual} ({report.ManualFiles.Length})",
                report.ManualFiles.Select(n => new DeploymentLine(n)).ToArray(), false);
    }

    private void OnPushed() => Dispatcher.UIThread.Post(() => Stale = true);

    public void Dispose()
    {
        root.Pushed -= OnPushed;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
