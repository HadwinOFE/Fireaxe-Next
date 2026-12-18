using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using FireAxe.Resources;
using FireAxe.ViewModels;

namespace FireAxe.Views;

public partial class AddonDependencyTreeWindow : Window
{
    private IDisposable? _registration;

    public AddonDependencyTreeWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            _registration?.Dispose();
            if (DataContext is AddonDependencyTreeViewModel model)
                _registration = model.Root.RegisterInvalidHandler(Close);
        };
        Closed += (_, _) => _registration?.Dispose();
    }

    private async void Unlink(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: AddonDependencyTreeViewModel.Row { Link: { } edge } }
            && DataContext is AddonDependencyTreeViewModel model)
        {
            await CommonMessageBoxes.Unlink(this, edge.Dependent, edge.DependencyId,
                AddonDependencyTreeViewModel.NameOf(edge.Dependency, edge.DependencyId));
            model.Refresh();
        }
    }

    private async void Cleanup(object? sender, RoutedEventArgs e)
    {
        if (DataContext is AddonDependencyTreeViewModel model &&
            await CommonMessageBoxes.Confirm(this, string.Format(Texts.DependencyConfirm, model.MissingCount))
            && model.Root.IsValid)
        {
            var result = AddonDependencyGraph.CleanupDanglingDependencies(model.Root);
            model.Refresh();
            await CommonMessageBoxes.ShowInfo(this, string.Format(Texts.DependencyResult, result.Links, result.Nodes));
        }
    }
}
