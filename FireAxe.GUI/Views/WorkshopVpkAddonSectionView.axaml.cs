using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Markup.Xaml;
using FireAxe.ViewModels;
using FireAxe.Resources;
using ReactiveUI;
using System;
using System.Reactive;
using System.Reactive.Disposables;
using ReactiveUI.Avalonia;
using System.Reactive.Disposables.Fluent;

namespace FireAxe.Views;

public partial class WorkshopVpkAddonSectionView : ReactiveUserControl<WorkshopVpkAddonViewModel>
{
    public WorkshopVpkAddonSectionView()
    {
        InitializeComponent();

        this.WhenActivated((MultipleDisposable disposables) =>
        {

        });

        this.RegisterViewModelConnection((viewModel, disposables) =>
        {
            var owner = this.GetRootWindow();
            viewModel.ShowResultAfterRemoval = message => CommonMessageBoxes.ShowInfo(owner, message);
            viewModel.ShowExceptionAfterRemoval = ex => CommonMessageBoxes.ShowException(owner, ex);
            Disposable.Create(() =>
            {
                viewModel.ShowResultAfterRemoval = null;
                viewModel.ShowExceptionAfterRemoval = null;
            }).DisposeWith(disposables);
            ResultNoticeHost? Notices() => this.FindAncestorOfType<AddonNodeExplorerView>()?.Notices;
            viewModel.ConfirmRedownload.RegisterHandler(async context =>
            {
                context.SetOutput(await CommonMessageBoxes.ConfirmRedownload(this.GetRootWindow()));
            }).DisposeWith(disposables);
            viewModel.SaveRawArchiveFileInteraction.RegisterHandler(async context =>
            {
                string ext = context.Input.Extension;
                string? path = await CommonMessageBoxes.SaveFile(this.GetRootWindow(), new SaveFileOptions
                {
                    Title = Texts.SaveRawWorkshopFileAs,
                    SuggestedFileName = context.Input.SuggestedFileName,
                    DefaultFileExtension = ext,
                    FilePatterns = string.Equals(ext, "vpk", StringComparison.OrdinalIgnoreCase)
                        ? ["*.vpk", "*"]
                        : [$"*.{ext}", "*.vpk", "*"]
                });
                context.SetOutput(path);
            }).DisposeWith(disposables);
            viewModel.ShowSaveRawArchiveResultInteraction.RegisterHandler(async context =>
            {
                await CommonMessageBoxes.ShowInfo(this.GetRootWindow(), context.Input);
                context.SetOutput(Unit.Default);
            }).DisposeWith(disposables);
            viewModel.ShowScanFailureInteraction.RegisterHandler(async context =>
            {
                if (Notices() is { } notices)
                    notices.ShowFailure(NoticeOperation.ScanAddon, Texts.VpkScanFailed,
                        $"{viewModel.Addon?.Name}\n{ObjectExplanationManager.Default.Get(context.Input, ExceptionExplanationScene.Notice)}",
                        viewModel.DeleteRedundantVpkFilesCommand);
                else
                    await CommonMessageBoxes.ShowException(this.GetRootWindow(), context.Input);
                context.SetOutput(Unit.Default);
            }).DisposeWith(disposables);
            viewModel.ShowExceptionInteraction.RegisterHandler(async context =>
            {
                await CommonMessageBoxes.ShowException(this.GetRootWindow(), context.Input);
                context.SetOutput(Unit.Default);
            }).DisposeWith(disposables);
            viewModel.ConfirmDeleteRedundantVpkFilesInteraction.RegisterHandler(async context =>
            {
                var notices = Notices();
                notices?.ClearOperation(NoticeOperation.ScanAddon);
                context.SetOutput(await CommonMessageBoxes.ConfirmRedundantVpkDeletion(this.GetRootWindow(), notices, context.Input));
            }).DisposeWith(disposables);
            viewModel.ShowDeleteRedundantVpkFilesSuccessInteraction.RegisterHandler(async context =>
            {
                await CommonMessageBoxes.ShowRedundantVpkDeletionResult(this.GetRootWindow(), Notices(), context.Input);
                context.SetOutput(Unit.Default);
            }).DisposeWith(disposables);
            viewModel.ConfirmConvertToLocalInteraction.RegisterHandler(async context =>
            {
                Notices()?.ClearOperation(NoticeOperation.Convert);
                bool confirm = await CommonMessageBoxes.ConfirmDanger(this.GetRootWindow(), context.Input, Texts.ConvertToLocalAddon);
                context.SetOutput(confirm);
            }).DisposeWith(disposables);
            Disposable.Create(viewModel.CancelReview).DisposeWith(disposables);
            viewModel.ReviewDependenciesInteraction.RegisterHandler(async context =>
            {
                context.SetOutput(await WorkshopDependencyWindow.ReviewAsync(this.GetRootWindow(), context.Input));
            }).DisposeWith(disposables);
            viewModel.RouteToCollectionInteraction.RegisterHandler(context =>
            {
                var addon = viewModel.Addon;
                if (addon is not null)
                {
                    var window = new NewWorkshopCollectionWindow
                    {
                        DataContext = new NewWorkshopCollectionViewModel(addon.Root, addon.Parent as AddonGroup, context.Input.ToString())
                    };
                    window.Show();
                    window.Activate();
                }
                context.SetOutput(Unit.Default);
            }).DisposeWith(disposables);
            viewModel.ShowConversionBlockedInteraction.RegisterHandler(async context =>
            {
                var (reason, busy) = context.Input;
                if (Notices() is { } notices)
                    notices.ShowFailure(NoticeOperation.Convert, Texts.ConversionBlocked,
                        $"{viewModel.Addon?.Name}\n{reason}", busy ? viewModel.ConvertToLocalCommand : null);
                else
                    await CommonMessageBoxes.ShowInfo(this.GetRootWindow(), reason);
                context.SetOutput(Unit.Default);
            }).DisposeWith(disposables);
            viewModel.ShowConvertToLocalResultInteraction.RegisterHandler(async context =>
            {
                await CommonMessageBoxes.ShowInfo(this.GetRootWindow(), context.Input);
                context.SetOutput(Unit.Default);
            }).DisposeWith(disposables);
        });
    }
}
