using System;
using Avalonia.Controls;
using FireAxe.ViewModels;

namespace FireAxe.Views;

public partial class VpkDuplicateFinderWindow : Window
{
    public VpkDuplicateFinderWindow()
    {
        InitializeComponent();
        IDisposable? registration = null;
        Opened += (_, _) =>
        {
            if (DataContext is VpkDuplicateFinderViewModel model)
                registration = model.Root.RegisterInvalidHandler(Close);
        };
        Closed += (_, _) =>
        {
            registration?.Dispose();
            (DataContext as VpkDuplicateFinderViewModel)?.Dispose();
            DataContext = null;
        };
    }
}
