using Avalonia.Media.Imaging;
using FireAxe.Resources;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace FireAxe.ViewModels;

public enum WorkshopChoice { Cancel, Single, Collection, Apply, Retry }

public sealed class WorkshopReview
{
    public CancellationToken Cancellation { get; private init; }
    public Task<WorkshopChoice?> Ready { get; private set; } = null!;
    public WorkshopDependencyViewModel? Model { get; private set; }

    public static async Task<(WorkshopChoice Choice, WorkshopVpkAddon? Main)> RunAsync(
        AddonRoot root, AddonGroup? parent, ulong id, WorkshopVpkAddon? target, bool recheck,
        Interaction<WorkshopReview, WorkshopChoice> prompt, Func<bool> current, CancellationToken token)
    {
        bool Active() => !token.IsCancellationRequested && root.IsValid && parent is not { IsValid: false } && current();
        while (Active())
        {
            using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
            using var rootInvalid = root.RegisterInvalidHandler(request.Cancel);
            using var parentInvalid = parent?.RegisterInvalidHandler(request.Cancel);
            using var targetInvalid = target?.RegisterInvalidHandler(request.Cancel);
            var review = new WorkshopReview { Cancellation = request.Token };
            async Task<WorkshopChoice?> LoadAsync()
            {
                try
                {
                    using var lease = root.ProxyGenerations!.Acquire();
                    var result = await WorkshopDependencies.ResolveAsync(id, lease.Http, root.SteamApiKey, request.Token, root.UseThirdPartyWorkshopApi);
                    if (!Active() || request.IsCancellationRequested) return WorkshopChoice.Cancel;
                    if (result.Items[0].Details?.IsCollection == true) return WorkshopChoice.Collection;
                    if (!recheck && !result.Incomplete && result.Items.Count == 1) return WorkshopChoice.Single;
                    review.Model = new WorkshopDependencyViewModel(result, root, parent, target, recheck);
                    return null;
                }
                catch (OperationCanceledException) { return WorkshopChoice.Cancel; }
            }

            review.Ready = LoadAsync();
            try
            {
                // Fast single-item lookups need no additional dialog.
                await Task.WhenAny(review.Ready, Task.Delay(600, request.Token));
                if (!Active() || request.IsCancellationRequested) break;
                WorkshopChoice? choice = review.Ready.IsCompleted ? await review.Ready : null;
                choice ??= await prompt.Handle(review);
                if (!Active() || request.IsCancellationRequested) break;
                if (choice == WorkshopChoice.Retry) continue;
                if (choice == WorkshopChoice.Apply && review.Model is { } model)
                {
                    var main = model.Plan.Apply(model.GroupNew && model.CanGroup ? model.GroupName : null, model.Link);
                    if (main is null) continue; // Library changed while the dialog was open.
                    return (WorkshopChoice.Apply, main);
                }
                return (choice.Value, null);
            }
            finally { request.Cancel(); }
        }
        return (WorkshopChoice.Cancel, null);
    }
}

public sealed class WorkshopDependencyViewModel : ViewModelBase
{
    private readonly AddonRoot _root;
    public WorkshopDependencyPlan Plan { get; }
    public Row[] Rows { get; }
    public bool Incomplete { get; }
    public bool CanApply { get; }
    public bool CanSingle { get; }
    public bool HasDependencies => Rows.Length > 1;
    public bool CanGroup => Rows.Any(row => row.Selected && row.Existing is null);
    public bool GroupNew { get; set => this.RaiseAndSetIfChanged(ref field, value); }
    public bool Link { get; set; } = true;
    public string GroupName { get; set; }
    public string Message { get; }
    public string Summary
    {
        get
        {
            var missing = Rows.Where(row => row.Selected && row.Entry.NeedsCheck).ToArray();
            string size = Utils.GetReadableBytes(missing.Sum(row => (double)(row.Entry.Item.Details?.FileSize ?? 0)));
            if (missing.Any(row => row.Entry.Item.Details?.FileSize is null)) size += " + ?";
            return Texts.RequiredSummary.FormatNoThrow(Rows.Count(row => row.Selected), missing.Length, size);
        }
    }

    public WorkshopDependencyViewModel(WorkshopDependencies result, AddonRoot root, AddonGroup? parent, WorkshopVpkAddon? target, bool recheck)
    {
        _root = root;
        Plan = new(result, root, parent, target);
        Rows = Plan.Entries.Select((entry, index) => new Row(entry, index == 0, SelectionChanged)).ToArray();
        Incomplete = result.Incomplete;
        CanApply = Rows[0].Entry.Item.Available && HasDependencies;
        CanSingle = !recheck;
        GroupNew = target is null && Rows[0].Existing is null && HasDependencies;
        string title = Rows[0].Title;
        string name = Regex.Replace(title, @"[\s\-–_:\[(]*\bpart\s*\d+(?:\s*(?:/|of)\s*\d+)?[\s\])]*$", "", RegexOptions.IgnoreCase);
        GroupName = string.IsNullOrWhiteSpace(name) ? title : name.Trim();
        Message = result.Truncated ? Texts.RequiredLimit : Incomplete ? Texts.RequiredIncomplete :
            HasDependencies ? Texts.RequiredHint : Texts.RequiredNone;
    }

    private void SelectionChanged()
    {
        this.RaisePropertyChanged(nameof(Summary));
        this.RaisePropertyChanged(nameof(CanGroup));
    }

    public void Select(bool value)
    {
        foreach (var row in Rows.Where(row => row.CanSelect)) row.Selected = value;
    }

    public async Task LoadImagesAsync(CancellationToken token)
    {
        using var gate = new SemaphoreSlim(3);
        await Task.WhenAll(Rows.Select(async row =>
        {
            if (string.IsNullOrEmpty(row.Entry.Item.Details?.PreviewUrl)) return;
            await gate.WaitAsync(token);
            try
            {
                row.ImageError = null;
                var bitmap = await PreviewLoader.RemoteAsync(_root, row.Entry.Item.Details.PreviewUrl, null, 96, token);
                if (token.IsCancellationRequested) bitmap.Dispose();
                else
                {
                    row.Image?.Dispose();
                    row.Image = bitmap;
                }
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested) row.ImageError = PreviewLoader.Error(ex);
            }
            finally { gate.Release(); }
        }));
    }

    public sealed class Row(WorkshopDependencyPlan.Entry entry, bool main, Action changed) : ViewModelBase
    {
        public WorkshopDependencyPlan.Entry Entry => entry;
        public string Title => string.IsNullOrWhiteSpace(entry.Item.Details?.Title) ? entry.Item.Id.ToString() : entry.Item.Details.Title;
        public string Id => entry.Item.Id.ToString();
        public string Size => entry.Item.Details?.FileSize is { } size ? Utils.GetReadableBytes(size) : "?";
        public bool CanSelect => !main && entry.Item.Available;
        public bool Multiple => Matches.Count > 1;
        public IReadOnlyList<WorkshopVpkAddon> Matches => entry.Matches;
        public string? ImageError { get; set => this.RaiseAndSetIfChanged(ref field, value); }
        public Bitmap? Image { get; set => this.RaiseAndSetIfChanged(ref field, value); }

        public WorkshopVpkAddon? Existing
        {
            get => entry.Existing;
            set
            {
                if (value is null || value == entry.Existing) return;
                entry.Existing = value;
                this.RaisePropertyChanged();
                this.RaisePropertyChanged(nameof(Status));
                changed();
            }
        }
        public bool Selected
        {
            get => entry.Selected;
            set
            {
                if (!CanSelect || entry.Selected == value) return;
                entry.Selected = value;
                this.RaisePropertyChanged();
                changed();
            }
        }

        public string Status
        {
            get
            {
                var parts = new List<string>();
                if (main) parts.Add(Texts.RequiredMain);
                if (!entry.Item.Available) parts.Add(Texts.RequiredUnavailable);
                else
                {
                    if (Existing is not { IsValid: true } node) parts.Add(Texts.RequiredNew);
                    else
                    {
                        parts.Add(node.DownloadItem is not null ? Texts.RequiredDownloading :
                            entry.NeedsCheck ? Texts.RequiredMissing :
                            node.Problems.OfType<AddonUpdateAvailableProblem>().Any() ? Texts.RequiredUpdate : Texts.RequiredInstalled);
                        if (!node.IsEnabledInHierarchy) parts.Add(Texts.RequiredDisabled);
                        if (!Multiple) parts.Add(node.NodePath);
                    }
                    if (!entry.Item.Verified) parts.Add(Texts.RequiredUnknown);
                }
                if (entry.Converted) parts.Add(Texts.RequiredLocal);
                return string.Join(" · ", parts);
            }
        }
        public void OpenPage() => Utils.OpenWorkshopPage(entry.Item.Id);
    }
}
