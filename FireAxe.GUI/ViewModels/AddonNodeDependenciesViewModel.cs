using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using Avalonia.Threading;
using FireAxe.Resources;
using System.Collections.ObjectModel;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using DynamicData;
using DynamicData.Binding;
using ReactiveUI;

namespace FireAxe.ViewModels;

public class AddonNodeDependenciesViewModel : ViewModelBase, IActivatableViewModel, IValidity
{
    public class DependencyViewModel : AddonNodeSimpleViewModel
    {
        private readonly AddonNodeDependenciesViewModel _host;

        internal DependencyViewModel(AddonNodeDependenciesViewModel host, Guid dependencyId) : base(host.Addon.Root, dependencyId)
        {
            _host = host;
        }

        public AddonNode Owner => _host.Addon;
    }

    public sealed class DependentItemViewModel : AddonNodeSimpleViewModel
    {
        public DependentItemViewModel(AddonDependencyGraph.Edge edge, bool active) : base(edge.Dependent)
        {
            Link = edge;
            IsActiveEnablingCause = active;
            Status = AddonDependencyTreeViewModel.Status(edge.Dependent, edge.IsSyncedFromSource);
        }

        public AddonDependencyGraph.Edge Link { get; }
        public bool IsActiveEnablingCause { get; }
        public string Status { get; }
        public bool CanDisable => Link.Dependent.IsEnabled;
        public void Disable()
        {
            if (Link.Dependent.IsValid)
                AutoPushCoordinator.Edit(Link.Dependent.Root, () => { Link.Dependent.IsEnabled = false; });
        }
    }

    public IReadOnlyList<DependentItemViewModel> DependentViewModels { get; private set; } = [];
    public bool NoDependents => DependentViewModels.Count == 0;
    public string HeaderText => Addon.DependentAddonIds.Count + DependentViewModels.Count == 0
        ? Texts.Dependencies : string.Format(Texts.DependencyCounts, Addon.DependentAddonIds.Count, DependentViewModels.Count);
    public string? Hint { get; private set; }
    public bool HasActiveEnablingUpstream => Hint != null;
    public void OpenTree() => MessageBus.Current.SendMessage(new OpenDependencyTreeMessage(Addon));

    private void Refresh()
    {
        var graph = AddonDependencyGraph.Build(Addon.Root);
        DependentViewModels = graph.Dependents(Addon.Id)
            .Select(edge => new DependentItemViewModel(edge, graph.IsActive(edge)))
            .OrderByDescending(item => item.IsActiveEnablingCause).ToArray();
        Hint = !DependentViewModels.Any(item => item.IsActiveEnablingCause) ? null :
            DependentViewModels.Any(item => item.IsActiveEnablingCause && !item.Link.Dependent.IsEnabledInHierarchy)
                ? Texts.DependencyChainHint : Texts.DependencyActiveHint;
        this.RaisePropertyChanged(nameof(DependentViewModels));
        this.RaisePropertyChanged(nameof(HeaderText));
        this.RaisePropertyChanged(nameof(NoDependents));
        this.RaisePropertyChanged(nameof(Hint));
        this.RaisePropertyChanged(nameof(HasActiveEnablingUpstream));
    }

    private void Observe(MultipleDisposable disposables)
    {
        var root = Addon.Root;
        var subscriptions = new CompositeDisposable();
        bool queued = false;
        bool rebuild = false;
        void Queue()
        {
            if (queued) return;
            queued = true;
            Dispatcher.UIThread.Post(() =>
            {
                queued = false;
                if (subscriptions.IsDisposed || !Addon.IsValid) return;
                if (rebuild) Subscribe();
                Refresh();
            });
        }
        void StructureChanged(AddonNode node)
        {
            rebuild = true;
            Queue();
        }
        void Changed(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName is nameof(AddonNode.IsEnabled) or nameof(AddonNode.IsEnabledInHierarchy)
                or nameof(AddonNode.IsPendingDeletion) or nameof(AddonNode.Name)
                or nameof(RefAddonNode.SourceAddonId) or nameof(RefAddonNode.IsDependenciesSyncEnabled)) Queue();
        }
        void LinksChanged(object? sender, NotifyCollectionChangedEventArgs args) => Queue();
        void Subscribe()
        {
            subscriptions.Clear();
            rebuild = false;
            foreach (var node in root.GetDescendants())
            {
                INotifyCollectionChanged links = node.DependentAddonIds;
                links.CollectionChanged += LinksChanged;
                node.PropertyChanged += Changed;
                subscriptions.Add(Disposable.Create(() =>
                {
                    node.PropertyChanged -= Changed;
                    links.CollectionChanged -= LinksChanged;
                }));
            }
        }
        root.Deletions.Changed += Queue;
        root.DescendantNodeCreated += StructureChanged;
        root.DescendantNodeDestroyed += StructureChanged;
        root.DescendantNodeMoved += StructureChanged;
        Disposable.Create(() =>
        {
            subscriptions.Dispose();
            root.Deletions.Changed -= Queue;
            root.DescendantNodeCreated -= StructureChanged;
            root.DescendantNodeDestroyed -= StructureChanged;
            root.DescendantNodeMoved -= StructureChanged;
        }).DisposeWith(disposables);
        Subscribe();
        Refresh();
    }

    private bool _isValid = true;

    private ReadOnlyObservableCollection<DependencyViewModel> _dependencyViewModels = ReadOnlyObservableCollection<DependencyViewModel>.Empty;

    public AddonNodeDependenciesViewModel(AddonNode addon)
    {
        ArgumentNullException.ThrowIfNull(addon);

        Addon = addon;
        // The expander header is bound before the content is activated.
        if (addon.IsValid) Refresh();

        this.WhenActivated((MultipleDisposable disposables) =>
        {
            var addon = Addon;

            addon.RegisterInvalidHandler(() => IsValid = false)
                .DisposeWith(disposables);
            if (!IsValid)
            {
                return;
            }

            Observe(disposables);
            addon.DependentAddonIds.ToObservableChangeSet()
                .Transform(id => new DependencyViewModel(this, id))
                .Bind(out ReadOnlyObservableCollection<DependencyViewModel> dependencyViewModels)
                .Subscribe()
                .DisposeWith(disposables);
            DependencyViewModels = dependencyViewModels;
            Disposable.Create(() => DependencyViewModels = ReadOnlyObservableCollection<DependencyViewModel>.Empty)
                .DisposeWith(disposables);
        });
    }

    public ViewModelActivator Activator { get; } = new();

    public bool IsValid
    {
        get => _isValid;
        private set => this.RaiseAndSetIfChanged(ref _isValid, value);
    }

    public AddonNode Addon { get; }

    public ReadOnlyObservableCollection<DependencyViewModel> DependencyViewModels
    {
        get => _dependencyViewModels;
        private set => this.RaiseAndSetIfChanged(ref _dependencyViewModels, value);
    }
}
