using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using ReactiveUI;
using FireAxe.Resources;

namespace FireAxe.ViewModels;

public sealed class VpkAddonConflictListViewModel : ViewModelBase, IActivatableViewModel, IValidity, IDisposable
{
    private bool _disposed = false;
    private bool _valid = true;
    private bool _active = false;
    private bool _refreshing = false;

    private ObservableValidRefCollection<VpkAddonConflictingDetailsViewModel> _vpkConflictingDetailsViewModels = new();
    private ReadOnlyObservableCollection<VpkAddonConflictingDetailsViewModel> _vpkConflictingDetailsViewModelsReadOnly;

    private IEnumerable<ConflictingVpkFileWithAddonsViewModel> _conflictingFileWithAddonsViewModels = [];

    private readonly CancellationTokenSource _cts = new();

    public VpkAddonConflictListViewModel(AddonRoot addonRoot, IAppWindowManager? manager = null)
    {
        ArgumentNullException.ThrowIfNull(addonRoot);
        AddonRoot = addonRoot;
        Manager = manager;

        _vpkConflictingDetailsViewModelsReadOnly = _vpkConflictingDetailsViewModels.AsReadOnlyObservableCollection();

        RefreshCommand = ReactiveCommand.CreateFromTask(RefreshAsync);

        this.WhenActivated((MultipleDisposable disposables) =>
        {
            addonRoot.RegisterInvalidHandler(() => { CancelComparisons(); IsValid = false; })
                .DisposeWith(disposables);
            if (!IsValid)
            {
                return;
            }

            _active = true;
            MessageBus.Current.Listen<ConflictScan>()
                .Where(scan => scan.Root == AddonRoot)
                .Subscribe(scan => Display(scan.Result)).DisposeWith(disposables);

            Disposable.Create(() =>
            {
                _active = false;
                CancelComparisons();
            }).DisposeWith(disposables);

            RefreshCommand.Execute().Subscribe();
        });
    }

    public ViewModelActivator Activator { get; } = new();

    public bool IsValid
    {
        get => _valid;
        private set => this.RaiseAndSetIfChanged(ref _valid, value);
    }

    public AddonRoot AddonRoot { get; }

    public bool IsRefreshing
    {
        get => _refreshing;
        private set => this.RaiseAndSetIfChanged(ref _refreshing, value);
    }

    public ReadOnlyObservableCollection<VpkAddonConflictingDetailsViewModel> VpkConflictingDetailsViewModels => _vpkConflictingDetailsViewModelsReadOnly;

    public IEnumerable<ConflictingVpkFileWithAddonsViewModel> ConflictingFileWithAddonsViewModels
    {
        get => _conflictingFileWithAddonsViewModels;
        private set => this.RaiseAndSetIfChanged(ref _conflictingFileWithAddonsViewModels, value);
    }

    public ReactiveCommand<RxVoid, RxVoid> RefreshCommand { get; }

    public Interaction<Exception, Unit> ShowExceptionInteraction { get; } = new();

    public void Dispose()
    {
        if (!_disposed)
        {
            CancelComparisons();
            IsValid = false;

            _vpkConflictingDetailsViewModels.Dispose();

            _cts.Cancel();
            _cts.Dispose();

            _disposed = true;
        }
    }

    public IAppWindowManager? Manager { get; }
    private VpkAddonConflictResult? _result;
    private static readonly string[] Directories = ["models/", "materials/", "sound/", "scripts/", "maps/"];
    public string[] Types { get; } = [Texts.ConflictIgnoreAll, Texts.ConflictIgnoreModels, Texts.ConflictIgnoreMaterials,
        Texts.ConflictIgnoreSounds, Texts.ConflictIgnoreScripts, Texts.ConflictIgnoreMaps, Texts.ConflictIgnoreOther];

    public int TypeIndex
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            Filter();
        }
    }

    public string Search
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            Filter();
        }
    } = "";

    private void Display(VpkAddonConflictResult result)
    {
        _result = result;
        Filter();
    }

    public ConflictBatchViewModel Batch { get; } = new();

    private void CancelComparisons()
    {
        Batch.Cancel();
        foreach (var file in ConflictingFileWithAddonsViewModels) file.Dispose();
        foreach (var details in VpkConflictingDetailsViewModels) details.CancelComparisons();
    }

    private void Filter()
    {
        if (_result is not { } result || !IsValid) return;
        CancelComparisons();
        var query = Search?.Trim() ?? "";
        bool Matches(string file)
        {
            var index = Array.FindIndex(Directories, dir => file.StartsWith(dir, StringComparison.OrdinalIgnoreCase));
            if (TypeIndex > 0 && TypeIndex != (index < 0 ? Directories.Length + 1 : index + 1)) return false;
            return true;
        }

        bool MatchesName(VpkAddon addon) => addon.IsValid && addon.Name.Contains(query, StringComparison.OrdinalIgnoreCase);
        bool MatchesPath(string file) => file.Contains(query, StringComparison.OrdinalIgnoreCase);
        var files = result.ConflictingFiles.Where(Matches)
            .Where(file => MatchesPath(file) || result.GetConflictingAddons(file).Any(MatchesName)).ToHashSet();
        _vpkConflictingDetailsViewModels.Reset(result.ConflictingAddons
            .Where(a => a.IsValid && result.GetConflictingFiles(a).Any(file => files.Contains(file) && (MatchesName(a) || MatchesPath(file))))
            .Select(a => new VpkAddonConflictingDetailsViewModel(a, result, files)));
        var rows = files.Select(file => new ConflictingVpkFileWithAddonsViewModel(
            file, AddonRoot, result.GetConflictingAddons(file).Where(a => a.IsValid).Select(a => a.Id), result)).ToArray();
        ConflictingFileWithAddonsViewModels = rows;
        _ = Batch.ResetAsync(rows);
    }

    private async Task RefreshAsync()
    {
        this.ThrowIfInvalid();

        if (IsRefreshing)
        {
            return;
        }

        IsRefreshing = true;
        try
        {
            CancelComparisons();
            _result = null;
            _vpkConflictingDetailsViewModels.Clear();
            ConflictingFileWithAddonsViewModels = [];
            await Batch.ResetAsync([]);

            var cancellationToken = _cts.Token;
            var addonRoot = AddonRoot;

            VpkAddonConflictResult conflictResult;
            try
            {
                conflictResult = await addonRoot.CheckVpkAddonConflictsAsync().WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                if (_active)
                {
                    await ShowExceptionInteraction.Handle(ex);
                }
                return;
            }

            if (!IsValid)
            {
                return;
            }

            Display(conflictResult);
        }
        finally
        {
            IsRefreshing = false;
        }
    }
}