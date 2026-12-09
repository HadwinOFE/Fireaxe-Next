using System;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using FireAxe.Resources;
using FireAxe.ViewModels;
using ReactiveUI;
using ReactiveUI.Avalonia;

namespace FireAxe.Views;

public partial class IgnoredWorkshopUpdatesWindow : ReactiveWindow<IgnoredWorkshopUpdatesViewModel>
{
    public IgnoredWorkshopUpdatesWindow()
    {
        InitializeComponent();

        // New ignore records created while this window is open (via the
        // update prompt) are picked up on activation, not by watching the
        // whole tree.
        Activated += (_, _) => ViewModel?.Refresh();

        this.WhenActivated((MultipleDisposable disposables) =>
        {

        });

        this.RegisterViewModelConnection((viewModel, disposables) =>
        {
            viewModel.RegisterInvalidHandler(Close)
                .DisposeWith(disposables);
            if (!viewModel.IsValid)
            {
                return;
            }
            viewModel.ConfirmCancelAllIgnoresInteraction.RegisterHandler(async context =>
            {
                bool confirm = await CommonMessageBoxes.Confirm(
                    this, Texts.ConfirmCancelAllIgnoresMessage.FormatNoThrow(context.Input));
                context.SetOutput(confirm);
            }).DisposeWith(disposables);
        });
    }
}
