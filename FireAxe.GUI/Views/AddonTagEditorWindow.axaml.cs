using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using FireAxe.ViewModels;
using ReactiveUI;
using System;
using System.Reactive.Disposables;
using System.Reactive;
using FireAxe.Resources;
using ReactiveUI.Avalonia;
using System.Reactive.Disposables.Fluent;

namespace FireAxe.Views;

public partial class AddonTagEditorWindow : ReactiveWindow<AddonTagEditorViewModel>
{
    public AddonTagEditorWindow()
    {
        InitializeComponent();

        this.WhenActivated((MultipleDisposable disposables) =>
        {

        });

        this.RegisterViewModelConnection(ConnectViewModel);
    }

    private void ConnectViewModel(AddonTagEditorViewModel viewModel, CompositeDisposable disposables)
    {
        viewModel.RegisterInvalidHandler(Close)
            .DisposeWith(disposables);
        if (!viewModel.IsValid)
        {
            return;
        }

        viewModel.AddTagInteraction.RegisterHandler(async (context) =>
        {
            var addTagWindow = new AddAddonTagWindow()
            {
                DataContext = new AddAddonTagViewModel(viewModel.Addon.Root)
            };
            addTagWindow.Input = context.Input;
            var result = await addTagWindow.ShowDialog<string>(this);
            context.SetOutput(result);
        }).DisposeWith(disposables);
        viewModel.ShowInputCannotBeEmptyInteraction.RegisterHandler(async (context) =>
        {
            await CommonMessageBoxes.ShowWarning(this, Texts.InputCannotBeEmptyMessage, Texts.Warning);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);
        viewModel.ShowTagExistInteraction.RegisterHandler(async (context) =>
        {
            await CommonMessageBoxes.ShowWarning(this, Texts.TagNameExistMessage, Texts.Warning);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);
    }
}