using Avalonia.Controls;
using Avalonia.Input;
using FireAxe.ViewModels;
using FireAxe.Resources;
using ReactiveUI;
using System;
using System.Reactive.Disposables;
using System.Reactive;
using System.Reactive.Linq;
using ReactiveUI.Avalonia;
using System.Reactive.Disposables.Fluent;

namespace FireAxe.Views;

public partial class MainWindow : ReactiveWindow<MainWindowViewModel>
{
    private WindowReference<CheckingUpdateWindow>? _checkingUpdateWindow = null;

    public MainWindow()
    {
        InitializeComponent();
#if DEBUG
        debugCrashSeparator.IsVisible = true;
        debugCrashMenuItem.IsVisible = true;
#endif

        this.WhenAnyValue(x => x.ViewModel)
            .Subscribe(viewModel =>
            {
                if (viewModel is null)
                {
                    return;
                }

                var settings = viewModel.AppSettings;
                if (settings.MainWindowWidth is { } width)
                {
                    Width = width;
                }
                if (settings.MainWindowHeight is { } height)
                {
                    Height = height;
                }
            });
        this.WhenAnyValue(x => x.Width)
            .Subscribe(width =>
            {
                if (ViewModel is { } viewModel)
                {
                    if (WindowState == WindowState.Normal)
                    {
                        viewModel.AppSettings.MainWindowWidth = width;
                    }
                }
            });
        this.WhenAnyValue(x => x.Height)
            .Subscribe(height =>
            {
                if (ViewModel is { } viewModel)
                {
                    if (WindowState == WindowState.Normal)
                    {
                        viewModel.AppSettings.MainWindowHeight = height;
                    }
                }
            });
        this.WhenAnyValue(x => x.WindowState)
            .Subscribe(windowState =>
            {
                if (windowState != WindowState.Minimized)
                {
                    ViewModel?.AppSettings.IsMainWindowMaximized = windowState == WindowState.Maximized;
                }
            });

        // Opening the last directory can immediately report a read or backup failure.
        this.RegisterViewModelConnection(ConnectViewModel);
        this.WhenActivated((MultipleDisposable disposables) =>
        {
            this.WhenAnyValue(x => x.ViewModel)
                .Subscribe(viewModel =>
                {
                    if (viewModel is null)
                    {
                        return;
                    }

                    var settings = viewModel.AppSettings;
                    if (settings.IsMainWindowMaximized)
                    {
                        WindowState = WindowState.Maximized;
                    }
                })
                .DisposeWith(disposables);

            ViewModel?.InitIfNot();
        });
    }

    private void ConnectViewModel(MainWindowViewModel viewModel, CompositeDisposable disposables)
    {
        viewModel.SaveFailureInteraction.RegisterHandler(async context =>
        {
            var (settings, error) = context.Input;
            context.SetOutput(await CommonMessageBoxes.GetSaveFailureChoice(this, settings, error));
        }).DisposeWith(disposables);
        viewModel.ChooseOpenDirectoryInteraction.RegisterHandler(async (context) =>
        {
            context.SetOutput(await CommonMessageBoxes.ChooseDirectory(this, new ChooseDirectoryOptions { Title = Texts.OpenDirectory }));
        }).DisposeWith(disposables);
        viewModel.ChooseAddonRootFileToImportInteraction.RegisterHandler(async context =>
        {
            context.SetOutput(await CommonMessageBoxes.ChooseFile(this, new ChooseFileOptions
            {
                Title = Texts.ImportAddonRootFile,
                FilePatterns = ["*.addonroot"]
            }));
        }).DisposeWith(disposables);
        viewModel.SaveAddonRootFileInteraction.RegisterHandler(async context =>
        {
            context.SetOutput(await CommonMessageBoxes.SaveFile(this, new SaveFileOptions
            {
                Title = Texts.SaveAddonRootFile,
                FilePatterns = ["*.addonroot"],
                DefaultFileExtension = ".addonroot"
            }));
        }).DisposeWith(disposables);

        viewModel.ShowAddonRootDeserializationExceptionInteraction.RegisterHandler(async context =>
        {
            await CommonMessageBoxes.ShowException(this, context.Input, Texts.AddonRootDeserializationExceptionMessage);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);

        viewModel.ShowImportResultInteraction.RegisterHandler(async context =>
        {
            var importResult = context.Input;
            var window = new AddonImportResultWindow
            {
                DataContext = new AddonImportResultViewModel(importResult)
            };
            await window.ShowDialog(this);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);
        viewModel.ShowImportErrorInteraction.RegisterHandler(async (context) =>
        {
            await CommonMessageBoxes.ShowException(this, context.Input, Texts.ImportErrorMessage);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);

        viewModel.ShowPushSuccessInteraction.RegisterHandler(async (context) =>
        {
            var result = context.Input;
            if (!result.HasFailures)
            {
                await CommonMessageBoxes.ShowInfo(this, Texts.PushSuccessMessage.FormatNoThrow(result.LinkedFileCount, Utils.GetReadableBytes(result.TotalFileSize)), Texts.Success);
            }
            else
            {
                var lines = new System.Collections.Generic.List<string>();
                int limit = Math.Min(10, result.FailedItems.Count);
                for (int i = 0; i < limit; i++)
                {
                    var item = result.FailedItems[i];
                    lines.Add($"• {item.AddonName}: {item.ErrorMessage}");
                }
                if (result.FailedItems.Count > limit)
                {
                    lines.Add($"… ({result.FailedItems.Count})");
                }
                string message = Texts.PushPartialFailureMessage.FormatNoThrow(
                    result.LinkedFileCount,
                    Utils.GetReadableBytes(result.TotalFileSize),
                    result.FailedItems.Count,
                    string.Join('\n', lines));
                await CommonMessageBoxes.ShowInfo(this, message, Texts.Warning);
            }
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);
        viewModel.ShowPushErrorInteraction.RegisterHandler(async (context) =>
        {
            await CommonMessageBoxes.ShowException(this, context.Input, Texts.PushErrorMessage);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);
        viewModel.ShowInvalidGamePathInteraction.RegisterHandler(async (context) =>
        {
            string msg = string.Format(Texts.InvalidGamePathMessage, context.Input);
            bool openSettings = await CommonMessageBoxes.ConfirmAction(
                this, msg, Texts.OpenSettings, Texts.Cancel, Texts.Error);
            context.SetOutput(openSettings);
        }).DisposeWith(disposables);

        viewModel.ConfirmDeleteRedundantVpkFilesInteraction.RegisterHandler(async context =>
        {
            var report = context.Input;
            if (report.IsEmpty)
            {
                await CommonMessageBoxes.ShowInfo(this, Texts.WorkshopVpkAddonDeleteRedundantVpkFilesReportEmptyMessage);
                context.SetOutput(false);
                return;
            }
            var count = report.Files.Count;
            var totalFileSize = Utils.GetReadableBytes(report.TotalFileSize);
            bool confirm = await CommonMessageBoxes.Confirm(this, Texts.WorkshopVpkAddonDeleteRedundantVpkFilesReportConfirmMessage.FormatNoThrow(count, totalFileSize));
            context.SetOutput(confirm);
        }).DisposeWith(disposables);
        viewModel.ShowDeleteRedundantVpkFilesSuccessInteraction.RegisterHandler(async context =>
        {
            var report = context.Input;
            var count = report.Files.Count;
            var totalFileSize = Utils.GetReadableBytes(report.TotalFileSize);
            await CommonMessageBoxes.ShowInfo(this, Texts.WorkshopVpkAddonDeleteRedundantVpkFilesReportSuccessMessage.FormatNoThrow(count, totalFileSize));
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);

        viewModel.ShowExceptionInteraction.RegisterHandler(async context =>
        {
            await CommonMessageBoxes.ShowException(this, context.Input);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);

        var showCheckingUpdateWindow = () =>
        {
            if (_checkingUpdateWindow == null || _checkingUpdateWindow.Get() == null)
            {
                var window = new CheckingUpdateWindow();
                window.Closed += (sender, args) =>
                {
                    ViewModel?.CancelCheckUpdate();
                };
                _checkingUpdateWindow = new(window);
            }
            var checkingUpdateWindow = _checkingUpdateWindow.Get()!;
            checkingUpdateWindow.Show();
            checkingUpdateWindow.Activate();
        };
        var closeCheckingUpdateWindow = () =>
        {
            _checkingUpdateWindow?.Get()?.Close();
        };
        viewModel.ShowCheckingUpdateWindow += showCheckingUpdateWindow;
        viewModel.CloseCheckingUpdateWindow += closeCheckingUpdateWindow;
        Disposable.Create(() =>
        {
            viewModel.ShowCheckingUpdateWindow -= showCheckingUpdateWindow;
            viewModel.CloseCheckingUpdateWindow -= closeCheckingUpdateWindow;
        })
        .DisposeWith(disposables);

        viewModel.ShowCheckUpdateFailedInteraction.RegisterHandler(async (context) =>
        {
            await CommonMessageBoxes.ShowInfo(this, Texts.FailedToGetLatestVersion, Texts.Error);
            context.SetOutput(Unit.Default);
        })
        .DisposeWith(disposables);
        viewModel.ShowUpdateRequestInteraction.RegisterHandler(async (context) =>
        {
            context.SetOutput(await CommonMessageBoxes.GetUpdateRequestReply(this, context.Input));
        })
        .DisposeWith(disposables);
        viewModel.ShowCurrentVersionLatestInteraction.RegisterHandler(async (context) =>
        {
            await CommonMessageBoxes.ShowInfo(this, Texts.CurrentVersionLatestMessage, Texts.Update);
            context.SetOutput(Unit.Default);
        })
        .DisposeWith(disposables);

        viewModel.ShowDontOpenGameAddonsDirectoryInteraction.RegisterHandler(async (context) =>
        {
            await CommonMessageBoxes.ShowInfo(this, Texts.DontOpenGameAddonsDirectory, Texts.Error);
            context.SetOutput(Unit.Default);
        })
        .DisposeWith(disposables);

        viewModel.ReviewDependenciesInteraction.RegisterHandler(async context =>
        {
            context.SetOutput(await WorkshopDependencyWindow.ReviewAsync(this, context.Input));
        }).DisposeWith(disposables);

        viewModel.ShowAutoDetectWorkshopItemLinkDialogInteraction.RegisterHandler(async (context) =>
        {
            var link = context.Input;
            bool confirm = await CommonMessageBoxes.Confirm(this, string.Format(Texts.AutoDetectWorkshopItemLinkDialogMessage, link), "");
            context.SetOutput(confirm);
        })
        .DisposeWith(disposables);

        viewModel.ConfirmOpenHigherVersionFileInteraction.RegisterHandler(async (context) =>
        {
            var path = context.Input;
            bool confirm = await CommonMessageBoxes.Confirm(this, $"{Texts.ConfirmOpenHigherVersionFileMessage}\n({path})", Texts.Warning);
            context.SetOutput(confirm);
        })
        .DisposeWith(disposables);

        viewModel.ShowSaveAddonRootFileSuccessInteraction.RegisterHandler(async context =>
        {
            var filePath = context.Input;
            await CommonMessageBoxes.ShowInfo(this, Texts.SaveAddonRootFileSuccess.FormatNoThrow(filePath));
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);

        viewModel.ShowItemsRandomSelectedInteraction.RegisterHandler(async context =>
        {
            int count = context.Input;
            if (count == 0)
            {
                await CommonMessageBoxes.ShowInfo(this, Texts.NoItemRandomSelected);
            }
            else
            {
                await CommonMessageBoxes.ShowInfo(this, Texts.ItemsRandomSelectedWithCount.FormatNoThrow(count));
            }
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);

        viewModel.ConfirmDeleteAddonsWithMissingFilesInteraction.RegisterHandler(async context =>
        {
            int count = context.Input;
            bool confirm = await CommonMessageBoxes.Confirm(this, Texts.ConfirmDeleteAddonsWithMissingFilesWithCount.FormatNoThrow(count));
            context.SetOutput(confirm);
        }).DisposeWith(disposables);
        viewModel.ShowAddonsWithMissingFilesNotFoundInteraction.RegisterHandler(async context =>
        {
            await CommonMessageBoxes.ShowInfo(this, Texts.AddonsWithMissingFilesNotFound);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);

        viewModel.ShowWorkshopUpdatePromptInteraction.RegisterHandler(async context =>
        {
            context.SetOutput(await CommonMessageBoxes.GetWorkshopUpdatePromptReply(this, context.Input));
        }).DisposeWith(disposables);
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (e.Handled || ViewModel is not { } vm)
        {
            return;
        }

        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.O)
        {
            if (!vm.IsOpeningDirectory && ((System.Windows.Input.ICommand)vm.OpenDirectoryCommand).CanExecute(null))
            {
                e.Handled = true;
                await vm.OpenDirectoryCommand.Execute();
            }
        }
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.OemComma)
        {
            if (((System.Windows.Input.ICommand)vm.OpenSettingsWindowCommand).CanExecute(null))
            {
                e.Handled = true;
                await vm.OpenSettingsWindowCommand.Execute();
            }
        }
    }
}
