using FireAxe.Resources;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;

namespace FireAxe.ViewModels;

internal sealed record ConflictChange(AddonRoot Root, string? GlobalFile = null);
internal sealed record ConflictScan(AddonRoot Root, VpkAddonConflictResult Result);

public sealed class VpkConflictIgnoreManagerViewModel : ViewModelBase, IActivatableViewModel, IValidity
{
    public sealed class ConflictIgnoreAddonRow(VpkAddon addon)
    {
        public VpkAddon Addon { get; } = addon;
        private CompactAddonPreviewViewModel? _preview;
        public CompactAddonPreviewViewModel Preview => _preview ??= new(Addon);

        public void Locate()
        {
            if (Addon.IsValid)
                MessageBus.Current.SendMessage(new AddonNodeJumpMessage(Addon));
        }

        public IEnumerable<LegacyRule> Files => Addon.ConflictIgnoringFiles.Select(file => new LegacyRule(Addon, file));
        public string Metadata => string.Join(" · ", Addon.Group?.NodePath ?? Texts.RootGroup,
            Addon is WorkshopVpkAddon ? Texts.ConflictIgnoreWorkshop : Texts.ConflictIgnoreLocal);
        public string Status => Addon.IsEnabledInHierarchy ? Texts.ConflictIgnoreOn : Texts.ConflictIgnoreOff;
    }

    public sealed record LegacyRule(VpkAddon Addon, string File);

    public VpkConflictIgnoreManagerViewModel(AddonRoot root, AppSettings settings)
    {
        Selected.CollectionChanged += (_, _) => this.RaisePropertyChanged(nameof(CanLocate));
        Root = root;
        Settings = settings;
        this.WhenActivated((MultipleDisposable disposables) =>
        {
            root.RegisterInvalidHandler(() => IsValid = false).DisposeWith(disposables);
            settings.WhenAnyValue(x => x.CustomVpkConflictIgnoreRules)
                .Subscribe(_ => this.RaisePropertyChanged(nameof(Rules))).DisposeWith(disposables);
            Refresh();
        });
    }

    public AddonRoot Root { get; }
    public AppSettings Settings { get; }
    public ViewModelActivator Activator { get; } = new();
    public bool IsValid { get; private set => this.RaiseAndSetIfChanged(ref field, value); } = true;
    public ConflictIgnoreAddonRow[] Rows { get; private set => this.RaiseAndSetIfChanged(ref field, value); } = [];
    public ConflictIgnoreAddonRow[] Legacy { get; private set => this.RaiseAndSetIfChanged(ref field, value); } = [];
    public bool HasLegacy => Legacy.Length > 0;
    public ObservableCollection<ConflictIgnoreAddonRow> Selected { get; } = [];
    public ObservableCollection<string> SelectedRules { get; } = [];
    public string Input { get; set => this.RaiseAndSetIfChanged(ref field, value); } = "";
    public string Search
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(Rules));
        }
    } = "";
    public string[] Rules => Settings.CustomVpkConflictIgnoreRules
        .Where(rule => rule.Contains(Search ?? "", StringComparison.OrdinalIgnoreCase)).ToArray();

    public void Refresh()
    {
        if (!Root.IsValid) return;
        var addons = Root.GetDescendants().OfType<VpkAddon>().ToArray();
        Rows = addons.Where(a => a.IsConflictCheckIgnored).Select(a => new ConflictIgnoreAddonRow(a)).ToArray();
        Legacy = addons.Where(a => a.ConflictIgnoringFiles.Count > 0).Select(a => new ConflictIgnoreAddonRow(a)).ToArray();
        this.RaisePropertyChanged(nameof(HasLegacy));
    }

    public void AddRules(IEnumerable<string> lines) =>
        Settings.CustomVpkConflictIgnoreRules = [.. Settings.CustomVpkConflictIgnoreRules, .. lines];

    public void Submit()
    {
        AddRules((Input ?? "").Split(['\r', '\n']));
        Input = "";
    }

    public void RemoveRules() =>
        Settings.CustomVpkConflictIgnoreRules = Settings.CustomVpkConflictIgnoreRules.Except(SelectedRules).ToArray();

    public bool CanLocate => Selected.Count == 1;

    public void Locate()
    {
        if (CanLocate)
            Selected[0].Locate();
    }

    public void Restore() => SetIgnored(Selected.Select(row => row.Addon), false);

    public void SetIgnored(IEnumerable<VpkAddon> addons, bool ignored)
    {
        foreach (var addon in addons.Where(a => a.IsValid && a.IsConflictCheckIgnored != ignored).ToArray())
            addon.IsConflictCheckIgnored = ignored;
        NotifyConflictChange();
    }

    public void Convert(ConflictIgnoreAddonRow row)
    {
        if (!row.Addon.IsValid) return;
        row.Addon.ConvertFileIgnoresToAddonIgnore();
        NotifyConflictChange();
    }

    public void RemoveFile(LegacyRule rule)
    {
        if (rule.Addon.IsValid && rule.Addon.RemoveConflictIgnoringFile(rule.File))
            NotifyConflictChange();
    }

    public void RemoveLegacy(ConflictIgnoreAddonRow row)
    {
        if (!row.Addon.IsValid) return;
        row.Addon.ClearConflictIgnoringFiles();
        NotifyConflictChange();
    }

    private void NotifyConflictChange()
    {
        Refresh();
        MessageBus.Current.SendMessage(new ConflictChange(Root));
    }
}
