using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;
using DynamicData;
using DynamicData.Binding;
using ReactiveUI;

namespace FireAxe.ViewModels;

public class VpkAddonConflictingDetailsViewModel : ViewModelBase, IActivatableViewModel, IValidity
{
    private bool _isValid = true;

    private ReadOnlyObservableCollection<ConflictingVpkAddonWithFilesViewModel> _conflictingAddonWithFilesViewModels = ReadOnlyObservableCollection<ConflictingVpkAddonWithFilesViewModel>.Empty;
    private ReadOnlyObservableCollection<ConflictingVpkFileWithAddonsViewModel> _conflictingFileWithAddonsViewModels = ReadOnlyObservableCollection<ConflictingVpkFileWithAddonsViewModel>.Empty;

    public ConflictingVpkFileWithAddonsViewModel.ConflictAddonEntryRow Card => field ??= new(new AddonNodeSimpleViewModel(Addon), Actions);
    public ConflictActions? Actions { get; }
    private readonly IReadOnlySet<string>? _visibleFiles;

    public VpkAddonConflictingDetailsViewModel(VpkAddon vpkAddon, VpkAddonConflictResult? result = null,
        IReadOnlySet<string>? visibleFiles = null)
    {
        ArgumentNullException.ThrowIfNull(vpkAddon);
        Addon = vpkAddon;
        Actions = result == null ? null : new ConflictActions(vpkAddon, result);
        _visibleFiles = visibleFiles;

        this.WhenActivated((MultipleDisposable disposables) =>
        {
            var addon = Addon;
            addon.RegisterInvalidHandler(() => { CancelComparisons(); IsValid = false; })
                .DisposeWith(disposables);
            if (!IsValid)
            {
                return;
            }

            var addonRoot = addon.Root;

            addon.ConflictingAddonIdsWithFiles
                .ToObservableChangeSet()
                .Filter(item => visibleFiles == null || item.Files.Any(visibleFiles.Contains))
                .Transform(item => new ConflictingVpkAddonWithFilesViewModel(addonRoot, item.AddonId,
                    visibleFiles == null ? item.Files : item.Files.Where(visibleFiles.Contains), result))
                .Bind(out ReadOnlyObservableCollection<ConflictingVpkAddonWithFilesViewModel> conflictingAddonWithFilesViewModels)
                .Subscribe()
                .DisposeWith(disposables);
            ConflictingAddonWithFilesViewModels = conflictingAddonWithFilesViewModels;

            addon.ConflictingFilesWithAddonIds
                .ToObservableChangeSet()
                .Filter(item => visibleFiles == null || visibleFiles.Contains(item.File))
                .Transform(item => new ConflictingVpkFileWithAddonsViewModel(item.File, addonRoot, item.AddonIds, result, addon))
                .DisposeMany()
                .Bind(out ReadOnlyObservableCollection<ConflictingVpkFileWithAddonsViewModel> conflictingFileWithAddonsViewModels)
                .Subscribe(changes => { _ = Batch.ResetAsync(conflictingFileWithAddonsViewModels); })
                .DisposeWith(disposables);
            ConflictingFileWithAddonsViewModels = conflictingFileWithAddonsViewModels;

            Disposable.Create(() =>
            {
                _ = Batch.ResetAsync([]);
                ConflictingAddonWithFilesViewModels = ReadOnlyObservableCollection<ConflictingVpkAddonWithFilesViewModel>.Empty;
                ConflictingFileWithAddonsViewModels = ReadOnlyObservableCollection<ConflictingVpkFileWithAddonsViewModel>.Empty;
            }).DisposeWith(disposables);
        });

        IgnoreAllConflictingFilesCommand = ReactiveCommand.CreateFromTask(async () =>
        {
            bool confirm = await ConfirmIgnoreAllConflictingFilesInteraction.Handle(Unit.Default);
            if (!confirm)
            {
                return;
            }

            IgnoreAllConflictingFiles();
        });
        RemoveAllConflictIgnoringFilesCommand = ReactiveCommand.CreateFromTask(async () =>
        {
            bool confirm = await ConfirmRemoveAllConflictIgnoringFilesInteraction.Handle(Unit.Default);
            if (!confirm)
            {
                return;
            }

            var addon = Addon;
            if (addon is null)
            {
                return;
            }

            addon.ClearConflictIgnoringFiles();
            NotifyConflictChange();
        });
    }

    public ConflictBatchViewModel Batch { get; } = new();

    internal void CancelComparisons()
    {
        Batch.Cancel();
        foreach (var file in ConflictingFileWithAddonsViewModels) file.Dispose();
    }

    public ViewModelActivator Activator { get; } = new();

    public bool IsValid
    {
        get => _isValid;
        private set => this.RaiseAndSetIfChanged(ref _isValid, value);
    }

    public VpkAddon Addon { get; }

    public ReadOnlyObservableCollection<ConflictingVpkAddonWithFilesViewModel> ConflictingAddonWithFilesViewModels
    {
        get => _conflictingAddonWithFilesViewModels;
        private set => this.RaiseAndSetIfChanged(ref _conflictingAddonWithFilesViewModels, value); 
    }

    public ReadOnlyObservableCollection<ConflictingVpkFileWithAddonsViewModel> ConflictingFileWithAddonsViewModels
    {
        get => _conflictingFileWithAddonsViewModels;
        private set => this.RaiseAndSetIfChanged(ref _conflictingFileWithAddonsViewModels, value);
    }

    public ReactiveCommand<RxVoid, RxVoid> IgnoreAllConflictingFilesCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> RemoveAllConflictIgnoringFilesCommand { get; }

    public Interaction<Unit, bool> ConfirmIgnoreAllConflictingFilesInteraction { get; } = new();

    public Interaction<Unit, bool> ConfirmRemoveAllConflictIgnoringFilesInteraction { get; } = new();

    private void NotifyConflictChange() => MessageBus.Current.SendMessage(new ConflictChange(Addon.Root));

    public void IgnoreGlobal(string file) => MessageBus.Current.SendMessage(new ConflictChange(Addon.Root, file));

    public void IgnoreConflictingFile(string? file)
    {
        if (file is null)
        {
            return;
        }

        var addon = Addon;
        if (addon is null)
        {
            return;
        }

        addon.AddConflictIgnoringFile(file);
        NotifyConflictChange();
    }

    public void RemoveConflictIgnoringFile(string? file)
    {
        if (file is null)
        {
            return;
        }

        var addon = Addon;
        if (addon is null)
        {
            return;
        }

        addon.RemoveConflictIgnoringFile(file);
        NotifyConflictChange();
    }

    public void IgnoreAllConflictingFiles()
    {
        var addon = Addon;
        if (addon is null)
        {
            return;
        }

        string[] files = [.. addon.ConflictingFilesWithAddonIds.Select(item => item.File).Where(f => _visibleFiles?.Contains(f) ?? true)];
        foreach (var file in files)
        {
            addon.AddConflictIgnoringFile(file);
        }
        NotifyConflictChange();
    }
}