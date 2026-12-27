using Avalonia;
using Microsoft.Extensions.DependencyInjection;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;

namespace FireAxe.ViewModels;

public class AddonNodeListItemViewModel : AddonNodeSimpleViewModel
{
    // Tile icons display at AddonTileSize (75 DIP) and grid icons at 40 DIP.
    // Decode at 160px: above twice the tile width (150px) so 200% display
    // scaling stays sharp, while each bitmap uses ~36% less memory than the
    // previous 200px decode across hundreds of realized tile items.
    public override int ImageDecodingWidth => 160;

    private bool _showSourceBadge = false;
    private string? _groupCountText = null;
    private string? _rawGroupCountText = null;
    private bool _isGroupCountVisible = false;

    public AddonNodeListItemViewModel(AddonNode addon) : base(addon)
    {
        this.WhenActivated((MultipleDisposable disposables) =>
        {
            var settings = (Application.Current as App)?.Services.GetService<AppSettings>();

            void Update()
            {
                var node = Addon;
                var target = node is RefAddonNode refNode ? refNode.ActualSourceAddon : node;
                ShowSourceBadge = (settings?.IsSourceBadgeVisible ?? true) && target is WorkshopVpkAddon;
                bool showCounts = settings?.IsGroupCountVisible ?? false;
                if (showCounts != _isGroupCountVisible)
                {
                    _isGroupCountVisible = showCounts;
                    RebuildCounts();
                }
                GroupCountText = _isGroupCountVisible ? _rawGroupCountText : null;
            }

            GroupCountTracker? tracker = null;
            RefAddonNode? trackedRef = null;

            void RebuildCounts()
            {
                tracker?.Dispose();
                tracker = null;
                if (trackedRef is not null)
                {
                    trackedRef.PropertyChanged -= OnRefPropertyChanged;
                    trackedRef = null;
                }
                GroupCountText = null;
                _rawGroupCountText = null;
                if (!_isGroupCountVisible)
                {
                    return;
                }
                var node = Addon;
                if (node is RefAddonNode refNode)
                {
                    trackedRef = refNode;
                    refNode.PropertyChanged += OnRefPropertyChanged;
                }
                var group = node as AddonGroup
                    ?? (node as RefAddonNode)?.ActualSourceAddon as AddonGroup;
                if (group is not null)
                {
                    tracker = new GroupCountTracker(group, text => { _rawGroupCountText = text; GroupCountText = _isGroupCountVisible ? text : null; });
                }
            }

            void OnRefPropertyChanged(object? sender, PropertyChangedEventArgs e)
            {
                if (e.PropertyName == nameof(RefAddonNode.SourceAddonId))
                {
                    RebuildCounts();
                }
            }

            this.WhenAnyValue(x => x.Addon).Subscribe(_ =>
            {
                Update();
                RebuildCounts();
            }).DisposeWith(disposables);
            if (settings is not null)
            {
                settings.WhenAnyValue(x => x.IsSourceBadgeVisible).Subscribe(_ => Update()).DisposeWith(disposables);
                settings.WhenAnyValue(x => x.IsGroupCountVisible).Subscribe(_ => Update()).DisposeWith(disposables);
            }
            Update();
            disposables.Add(Disposable.Create(() =>
            {
                tracker?.Dispose();
                if (trackedRef is not null)
                {
                    trackedRef.PropertyChanged -= OnRefPropertyChanged;
                }
            }));
        });
    }

    public bool ShowSourceBadge
    {
        get => _showSourceBadge;
        private set => this.RaiseAndSetIfChanged(ref _showSourceBadge, value);
    }

    /// <summary>Compact "(enabled/total)" descendant mod count for groups; null for non-groups.</summary>
    public string? GroupCountText
    {
        get => _groupCountText;
        private set => this.RaiseAndSetIfChanged(ref _groupCountText, value);
    }

    private sealed class GroupCountTracker : IDisposable
    {
        private readonly AddonGroup _root;
        private readonly Action<string?> _onChanged;
        private readonly Dictionary<AddonNode, bool> _counted = new();
        private readonly HashSet<AddonGroup> _groups = new();
        private int _enabled;
        private int _disabled;
        private bool _disposed;

        public GroupCountTracker(AddonGroup root, Action<string?> onChanged)
        {
            _root = root;
            _onChanged = onChanged;
            Attach(root);
            Notify();
        }

        private void Attach(AddonNode node)
        {
            if (node is AddonGroup group)
            {
                if (!_groups.Add(group))
                {
                    return;
                }
                ((INotifyCollectionChanged)group.Children).CollectionChanged += OnCollectionChanged;
                foreach (var child in group.Children)
                {
                    Attach(child);
                }
            }
            else if (_counted.TryAdd(node, node.IsEnabled))
            {
                node.PropertyChanged += OnNodePropertyChanged;
                if (node.IsEnabled) _enabled++; else _disabled++;
            }
        }

        private void Detach(AddonNode node)
        {
            if (node is AddonGroup group)
            {
                if (!_groups.Remove(group))
                {
                    return;
                }
                ((INotifyCollectionChanged)group.Children).CollectionChanged -= OnCollectionChanged;
                foreach (var child in group.Children)
                {
                    Detach(child);
                }
            }
            else if (_counted.Remove(node, out var wasEnabled))
            {
                node.PropertyChanged -= OnNodePropertyChanged;
                if (wasEnabled) _enabled--; else _disabled--;
            }
        }

        private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (_disposed)
            {
                return;
            }
            if (e.Action == NotifyCollectionChangedAction.Reset)
            {
                // Rebuild from scratch; sender group identity is not needed.
                foreach (var group in new List<AddonGroup>(_groups))
                {
                    ((INotifyCollectionChanged)group.Children).CollectionChanged -= OnCollectionChanged;
                }
                foreach (var node in new List<AddonNode>(_counted.Keys))
                {
                    node.PropertyChanged -= OnNodePropertyChanged;
                }
                _groups.Clear();
                _counted.Clear();
                _enabled = 0;
                _disabled = 0;
                Attach(_root);
            }
            else
            {
                if (e.OldItems is not null)
                {
                    foreach (AddonNode node in e.OldItems) Detach(node);
                }
                if (e.NewItems is not null)
                {
                    foreach (AddonNode node in e.NewItems) Attach(node);
                }
            }
            Notify();
        }

        private void OnNodePropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (_disposed || e.PropertyName != nameof(AddonNode.IsEnabled)
                || sender is not AddonNode node
                || !_counted.TryGetValue(node, out var wasEnabled)
                || wasEnabled == node.IsEnabled)
            {
                return;
            }
            _counted[node] = node.IsEnabled;
            if (node.IsEnabled) { _enabled++; _disabled--; }
            else { _disabled++; _enabled--; }
            Notify();
        }

        private void Notify() => _onChanged($"({_enabled}/{_enabled + _disabled})");

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            Detach(_root);
        }
    }
}
