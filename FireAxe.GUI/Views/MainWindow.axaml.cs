using Avalonia.Controls;
using Avalonia.Input;
using FireAxe.ViewModels;
using FireAxe.Resources;
using ReactiveUI;
using System;
using System.Runtime.InteropServices;
using System.Reactive.Disposables;
using System.Reactive;
using System.Reactive.Linq;
using ReactiveUI.Avalonia;
using System.Reactive.Disposables.Fluent;

namespace FireAxe.Views;

public partial class MainWindow : ReactiveWindow<MainWindowViewModel>
{
    internal void RestoreAndActivate()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (OperatingSystem.IsWindows() && TryGetPlatformHandle() is { } platform &&
            GetForegroundWindow() != platform.Handle)
        {
            var flash = new FlashInfo
            {
                Size = (uint)Marshal.SizeOf<FlashInfo>(),
                Window = platform.Handle,
                Flags = 2, // FLASHW_TRAY
                Count = 3,
            };
            FlashWindowEx(ref flash);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public IntPtr Window;
        public uint Flags, Count, Timeout;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FlashInfo info);

    public MainWindow()
    {
        InitializeComponent();
        resultStatus.Initialize(this, explorer);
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
            resultStatus.ClearOperation(NoticeOperation.Import);
            context.SetOutput(await CommonMessageBoxes.ChooseFile(this, new ChooseFileOptions
            {
                Title = Texts.ImportAddonRootFile,
                FilePatterns = ["*.addonroot"]
            }));
        }).DisposeWith(disposables);
        viewModel.SaveAddonRootFileInteraction.RegisterHandler(async context =>
        {
            resultStatus.ClearOperation(NoticeOperation.Export);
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

        viewModel.ShowImportResultInteraction.RegisterHandler(context =>
        {
            resultStatus.ShowImport(context.Input);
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
            static string PushText(string key) => Texts.ResourceManager.GetString(key, Texts.Culture)!;
            if (result.Status == AddonRoot.PushStatus.Cleared)
            {
                resultStatus.Enqueue(PushText("PushCleared"));
            }
            else if (!result.HasFailures)
            {
                resultStatus.Enqueue(Texts.PushSuccessMessage.FormatNoThrow(result.LinkedFileCount, Utils.GetReadableBytes(result.TotalFileSize)));
            }
            else
            {
                var lines = new System.Collections.Generic.List<string>();
                foreach (var item in result.FailedItems)
                {
                    string reason = item.Reason == AddonRoot.PushFailureReason.LinkError
                        ? item.ErrorMessage : PushText("PushSkip" + item.Reason);
                    lines.Add($"• {item.AddonName}: {reason}");
                }
                string message = result.Status == AddonRoot.PushStatus.NotReady
                    ? PushText("PushNotReady").FormatNoThrow(result.FailedItems.Count, string.Join('\n', lines))
                    : Texts.PushPartialFailureMessage.FormatNoThrow(result.LinkedFileCount,
                        Utils.GetReadableBytes(result.TotalFileSize), result.FailedItems.Count, string.Join('\n', lines));
                await CommonMessageBoxes.ShowInfo(this, message, Texts.Warning);
            }
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);
        viewModel.RequestPushElevationInteraction.RegisterHandler(async context =>
        {
            context.SetOutput(await CommonMessageBoxes.RequestPushElevation(this));
        }).DisposeWith(disposables);
        viewModel.ShowPushErrorInteraction.RegisterHandler(async (context) =>
        {
            if (context.Input is PushRecoveryException recovery)
            {
                var message = Texts.ResourceManager.GetString("PushRecoveryPaused", Texts.Culture)!;
                await CommonMessageBoxes.ShowError(this, message.FormatNoThrow(recovery.Journal), Texts.Warning);
            }
            else
            {
                await CommonMessageBoxes.ShowException(this, context.Input, Texts.PushErrorMessage);
            }
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);
        viewModel.ShowInvalidGamePathInteraction.RegisterHandler(async (context) =>
        {
            string msg = string.Format(Texts.InvalidGamePathMessage, context.Input);
            bool openSettings = await CommonMessageBoxes.ConfirmAction(
                this, msg, Texts.OpenSettings, Texts.Cancel, Texts.Error);
            context.SetOutput(openSettings);
        }).DisposeWith(disposables);

        viewModel.ShowScanFailureInteraction.RegisterHandler(context =>
        {
            var (error, selected) = context.Input;
            resultStatus.ShowFailure(selected ? NoticeOperation.ScanSelection : NoticeOperation.ScanAll,
                selected ? Texts.VpkSelectionScanFailed : Texts.VpkLibraryScanFailed,
                ObjectExplanationManager.Default.Get(error, ExceptionExplanationScene.Notice),
                selected ? viewModel.DeleteRedundantVpkFilesForSelectedItemsCommand : viewModel.DeleteRedundantVpkFilesCommand);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);
        viewModel.ConfirmDeleteRedundantVpkFilesInteraction.RegisterHandler(async context =>
        {
            var (report, selected) = context.Input;
            resultStatus.ClearOperation(selected ? NoticeOperation.ScanSelection : NoticeOperation.ScanAll);
            context.SetOutput(await CommonMessageBoxes.ConfirmRedundantVpkDeletion(this, resultStatus, report));
        }).DisposeWith(disposables);
        viewModel.ShowDeleteRedundantVpkFilesSuccessInteraction.RegisterHandler(async context =>
        {
            await CommonMessageBoxes.ShowRedundantVpkDeletionResult(this, resultStatus, context.Input);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);

        viewModel.ShowExceptionInteraction.RegisterHandler(async context =>
        {
            await CommonMessageBoxes.ShowException(this, context.Input);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);

        void ClearUpdate() => resultStatus.ClearOperation(NoticeOperation.Update);
        viewModel.ManualUpdateRequested += ClearUpdate;
        Disposable.Create(() => viewModel.ManualUpdateRequested -= ClearUpdate)
            .DisposeWith(disposables);

        viewModel.ShowCheckUpdateFailedInteraction.RegisterHandler(context =>
        {
            string details = context.Input.Failure switch
            {
                AppUpdateFailure.Http when context.Input.ResponseStatus is { } code =>
                    Texts.UpdateCheckHttpError.FormatNoThrow((int)code),
                AppUpdateFailure.Network => Texts.NetworkRequestExceptionMessage,
                AppUpdateFailure.Timeout => Texts.UpdateCheckTimeout,
                AppUpdateFailure.InvalidResponse => Texts.UpdateCheckInvalidResponse,
                _ => Texts.UpdateCheckUnexpected,
            };
            resultStatus.ShowOperation(NoticeOperation.Update, Texts.FailedToGetLatestVersion, details, () => viewModel.CheckUpdate(false));
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);
        viewModel.ShowUpdateRequestInteraction.RegisterHandler(async (context) =>
        {
            context.SetOutput(await CommonMessageBoxes.GetUpdateRequestReply(this, context.Input));
        })
        .DisposeWith(disposables);
        viewModel.ShowCurrentVersionLatestInteraction.RegisterHandler(context =>
        {
            resultStatus.ShowOperation(NoticeOperation.Update, Texts.CurrentVersionLatestMessage);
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

        viewModel.ShowFileImportedInteraction.RegisterHandler(context =>
        {
            resultStatus.Enqueue(Texts.ImportCompletedSuccessfullyWithCount.FormatNoThrow(context.Input));
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);
        viewModel.ShowImportFileFailureInteraction.RegisterHandler(context =>
        {
            var (filePath, error) = context.Input;
            var reason = error is AddonRootDeserializationException
                ? Texts.InvalidImportFile : ObjectExplanationManager.Default.Get(error, ExceptionExplanationScene.Notice);
            resultStatus.ShowFailure(NoticeOperation.Import, Texts.ImportErrorMessage,
                $"{filePath}\n{reason}", viewModel.ImportAddonRootFileCommand);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);

        viewModel.ShowExportResultInteraction.RegisterHandler(context =>
        {
            var (filePath, error, canRetry) = context.Input;
            if (error is null)
                resultStatus.ShowExport(filePath);
            else
                resultStatus.ShowFailure(NoticeOperation.Export, Texts.ExportFailed,
                    $"{filePath}\n{ObjectExplanationManager.Default.Get(error, ExceptionExplanationScene.Notice)}",
                    canRetry ? viewModel.ExportSelectedItemsAsAddonRootFile : null);
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);

        viewModel.ShowItemsRandomSelectedInteraction.RegisterHandler(context =>
        {
            int count = context.Input;
            if (count == 0)
            {
                resultStatus.Enqueue(Texts.NoItemRandomSelected, NoticeKind.Info);
            }
            else
            {
                resultStatus.Enqueue(Texts.ItemsRandomSelectedWithCount.FormatNoThrow(count));
            }
            context.SetOutput(Unit.Default);
        }).DisposeWith(disposables);

        viewModel.ConfirmDeleteAddonsWithMissingFilesInteraction.RegisterHandler(async context =>
        {
            int count = context.Input;
            bool confirm = await CommonMessageBoxes.Confirm(this, Texts.ConfirmDeleteAddonsWithMissingFilesWithCount.FormatNoThrow(count));
            context.SetOutput(confirm);
        }).DisposeWith(disposables);
        viewModel.ShowAddonsWithMissingFilesNotFoundInteraction.RegisterHandler(context =>
        {
            resultStatus.Enqueue(Texts.AddonsWithMissingFilesNotFound, NoticeKind.Info);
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

#if DEBUG
        // Exercise queue overflow and placement without checking GitHub or pushing mods.
        if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key == Key.F8)
        {
            e.Handled = true;
            for (int i = 1; i <= 4; i++)
            {
                string message = i % 2 == 0 ? Texts.PushSuccessMessage.FormatNoThrow(12, "45 MB")
                                             : Texts.CurrentVersionLatestMessage;
                resultStatus.Enqueue($"[Debug {i}/4] {message}");
            }
            return;
        }
#endif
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
