using System;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using FireAxe.ViewModels;
using Serilog;

namespace FireAxe.Views;

public partial class VpkResourceUsageWindow : Window
{
    private IDisposable? _registration;
    private VpkResourceUsageViewModel? Model => DataContext as VpkResourceUsageViewModel;

    public VpkResourceUsageWindow()
    {
        InitializeComponent();
        Opened += async (_, _) =>
        {
            if (Model is not { } model) return;
            _registration = model.Root.RegisterInvalidHandler(Close);
            await model.Scan();
        };
        Closed += (_, _) =>
        {
            _registration?.Dispose();
            Model?.Dispose();
            DataContext = null;
        };
    }

    private async void Copy(object? sender, RoutedEventArgs args)
    {
        if (Model?.Selected is not { } row || Clipboard is not { } clipboard) return;
        try { await clipboard.SetTextAsync(row.Details); }
        catch (Exception ex) { Log.Warning(ex, "Cannot copy VPK usage"); }
    }
}
