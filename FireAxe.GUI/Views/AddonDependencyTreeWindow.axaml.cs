using System;
using Avalonia.Controls;
using Avalonia.Input;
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
        rows.AddHandler(KeyDownEvent, NavigateTree, RoutingStrategies.Tunnel);
        DataContextChanged += (_, _) =>
        {
            _registration?.Dispose();
            if (DataContext is AddonDependencyTreeViewModel model)
                _registration = model.Root.RegisterInvalidHandler(Close);
        };
        Closed += (_, _) => _registration?.Dispose();
    }

    private void NavigateTree(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Right or Key.Left) ||
            DataContext is not AddonDependencyTreeViewModel model ||
            rows.SelectedItem is not AddonDependencyTreeViewModel.DependencyTreeRow row) return;

        e.Handled = true;
        if (e.Key == Key.Right)
        {
            if (!row.IsExpanded)
                model.Expand(row);
            else if (rows.SelectedIndex + 1 < model.VisibleRows.Count &&
                     model.VisibleRows[rows.SelectedIndex + 1].Parent == row)
                SelectRow(rows.SelectedIndex + 1);
        }
        else if (row.IsExpanded)
            model.Collapse(row);
        else if (row.Parent != null)
            SelectRow(model.VisibleRows.IndexOf(row.Parent));

        void SelectRow(int index)
        {
            rows.SelectedIndex = index;
            rows.ScrollIntoView(index);
            rows.ContainerFromIndex(index)?.Focus(NavigationMethod.Directional);
        }
    }

    private async void Unlink(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: AddonDependencyTreeViewModel.DependencyTreeRow { Link: { } edge } }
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
            await CommonMessageBoxes.ConfirmDanger(this, string.Format(Texts.DependencyConfirm, model.MissingCount))
            && model.Root.IsValid)
        {
            var result = AddonDependencyGraph.CleanupDanglingDependencies(model.Root);
            model.Refresh();
            await CommonMessageBoxes.ShowInfo(this, string.Format(Texts.DependencyResult, result.Links, result.Nodes));
        }
    }
}
