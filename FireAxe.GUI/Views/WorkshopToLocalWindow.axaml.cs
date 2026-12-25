using Avalonia.Controls;
using Avalonia.Interactivity;
using FireAxe.Resources;
using FireAxe.ViewModels;
using System;
using System.Collections.Generic;

namespace FireAxe.Views;

public partial class WorkshopToLocalWindow : Window
{
    public WorkshopToLocalWindow()
    {
        InitializeComponent();
        Closing += (_, args) =>
        {
            if (args.CloseReason == WindowCloseReason.WindowClosing &&
                DataContext is WorkshopToLocalViewModel { IsBusy: true, RootIsValid: true }) args.Cancel = true;
        };
    }

    private async void AddMods(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not WorkshopToLocalViewModel { RootIsValid: true, IsBusy: false } model) return;
        var picker = new AddonNodePickerWindow
        {
            Title = Texts.LocalAdd,
            DataContext = new AddonNodePickerViewModel(model.Root) { AllowMultiple = true }
        };
        var nodes = await picker.ShowDialog<IReadOnlyList<AddonNode>>(this);
        if (nodes != null && model.RootIsValid) model.AddNodes(nodes);
    }

    private async void ConvertSelected(object? sender, RoutedEventArgs args)
    {
        try
        {
            if (DataContext is WorkshopToLocalViewModel model)
                await model.ConvertAsync(text => CommonMessageBoxes.ConfirmDanger(this, text, Texts.WorkshopToLocal));
        }
        catch (Exception ex)
        {
            if (IsVisible) await CommonMessageBoxes.ReportEventError(this, ex);
        }
    }
}
