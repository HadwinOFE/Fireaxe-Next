using System;
using System.Threading.Tasks;
using FireAxe.Resources;
using FireAxe.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Irihi.Avalonia.Shared.Contracts;
using Avalonia.Platform.Storage;
using System.IO;
using Serilog;
using Ursa.Controls;
using System.Collections.Generic;
using System.Linq;

namespace FireAxe.Views;

public static class CommonMessageBoxes
{
    public static Task<IReadOnlyList<string>> ChooseDirectories(Window ownerWindow, ChooseDirectoryOptions options)
    {
        ArgumentNullException.ThrowIfNull(ownerWindow);
        ArgumentNullException.ThrowIfNull(options);

        return ChooseDirectories(ownerWindow, options, true);
    }

    public static async Task<string?> ChooseDirectory(Window ownerWindow, ChooseDirectoryOptions options)
    {
        ArgumentNullException.ThrowIfNull(ownerWindow);
        ArgumentNullException.ThrowIfNull(options);

        var result = await ChooseDirectories(ownerWindow, options, false);
        if (result.Count == 1)
        {
            return result[0];
        }
        return null;
    }

    private static async Task<IReadOnlyList<string>> ChooseDirectories(Window ownerWindow, ChooseDirectoryOptions options, bool allowMultiple)
    {
        var storage = ownerWindow.StorageProvider;
        using var startStorageFolder = options.StartDirectoryPath is null ? null : await TryGetExistingStorageFolderAsync(options.StartDirectoryPath, storage);
        var result = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = options.Title,
            SuggestedStartLocation = startStorageFolder,
            SuggestedFileName = options.SuggestedFileName,
            AllowMultiple = allowMultiple
        });
        return GetPath(result);
    }

    public static Task<IReadOnlyList<string>> ChooseFiles(Window ownerWindow, ChooseFileOptions options)
    {
        ArgumentNullException.ThrowIfNull(ownerWindow);
        ArgumentNullException.ThrowIfNull(options);

        return ChooseFiles(ownerWindow, options, true);
    }

    public static async Task<string?> ChooseFile(Window ownerWindow, ChooseFileOptions options)
    {
        ArgumentNullException.ThrowIfNull(ownerWindow);
        ArgumentNullException.ThrowIfNull(options);

        var result = await ChooseFiles(ownerWindow, options, false);
        if (result.Count == 1)
        {
            return result[0];
        }
        return null;
    }

    private static async Task<IReadOnlyList<string>> ChooseFiles(Window ownerWindow, ChooseFileOptions options, bool allowMultiple)
    {
        var storage = ownerWindow.StorageProvider;
        using var startStorageFolder = options.StartDirectoryPath is null ? null : await TryGetExistingStorageFolderAsync(options.StartDirectoryPath, storage);
        var result = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = options.Title,
            SuggestedStartLocation = startStorageFolder,
            SuggestedFileName = options.SuggestedFileName,
            AllowMultiple = allowMultiple,
            FileTypeFilter = options.FilePatterns?.Select(pattern => new FilePickerFileType(null) { Patterns = [pattern] }).ToArray() 
        });
        return GetPath(result);
    }

    public static async Task<string?> SaveFile(Window ownerWindow, SaveFileOptions options)
    {
        ArgumentNullException.ThrowIfNull(ownerWindow);
        ArgumentNullException.ThrowIfNull(options);

        var storage = ownerWindow.StorageProvider;
        using var startStorageFolder = options.StartDirectoryPath is null ? null : await TryGetExistingStorageFolderAsync(options.StartDirectoryPath, storage);
        var result = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = options.Title,
            SuggestedStartLocation = startStorageFolder,
            SuggestedFileName = options.SuggestedFileName,
            FileTypeChoices = options.FilePatterns?.Select(pattern => new FilePickerFileType(null) { Patterns = [pattern] }).ToArray(),
            DefaultExtension = options.DefaultFileExtension,
            ShowOverwritePrompt = true
        });
        if (result is not null && result.Path.IsFile)
        {
            return result.Path.LocalPath;
        }
        return null;
    }

    private static IReadOnlyList<string> GetPath(IEnumerable<IStorageItem> storageItems)
    {
        return storageItems.Where(storageFolder => storageFolder.Path.IsFile)
            .Select(storageFolder => storageFolder.Path.LocalPath)
            .ToArray();
    }

    private static async Task<IStorageFolder?> TryGetExistingStorageFolderAsync(string path, IStorageProvider storage)
    {
        try
        {
            if (Directory.Exists(path))
            {
                return await storage.TryGetFolderFromPathAsync(path);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, $"Exception occurred during {nameof(CommonMessageBoxes)}.{nameof(TryGetExistingStorageFolderAsync)}.");
        }
        return null;
    }

    public static async Task<bool> Confirm(Window ownerWindow, string message, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(ownerWindow);
        ArgumentNullException.ThrowIfNull(message);
        title ??= Texts.Confirm;  

        // Ursa MessageBoxWindow: CenterOwner via theme, Enter defaults to Yes.
        var result = await MessageBox.ShowAsync(ownerWindow, message, title,
            MessageBoxIcon.None, MessageBoxButton.YesNo);
        return result == MessageBoxResult.Yes;
    }

    internal static async Task<bool> ConfirmRedundantVpkDeletion(Window owner, ResultNoticeHost? notices,
        WorkshopVpkAddon.DeleteRedundantVpkFilesReport report)
    {
        if (!report.IsEmpty)
            return await ConfirmDanger(owner, Texts.WorkshopVpkAddonDeleteRedundantVpkFilesReportConfirmMessage
                .FormatNoThrow(report.Files.Count, Utils.GetReadableBytes(report.TotalFileSize)));

        var message = Texts.WorkshopVpkAddonDeleteRedundantVpkFilesReportEmptyMessage;
        if (notices is null) await ShowInfo(owner, message);
        else notices.Enqueue(message, NoticeKind.Info);
        return false;
    }

    internal static Task ShowRedundantVpkDeletionResult(Window owner, ResultNoticeHost? notices,
        WorkshopVpkAddon.DeleteRedundantVpkFilesReport report)
    {
        var message = Texts.WorkshopVpkAddonDeleteRedundantVpkFilesReportSuccessMessage
            .FormatNoThrow(report.Files.Count, Utils.GetReadableBytes(report.TotalFileSize));
        if (notices is null) return ShowInfo(owner, message);
        notices.Enqueue(message);
        return Task.CompletedTask;
    }

    // Destructive confirmations: Enter / Esc / closing the window all mean
    // "No" (default button), Yes is the red button that must be chosen
    // explicitly.
    public static Task<bool> ConfirmDanger(Window ownerWindow, string message, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(ownerWindow);
        ArgumentNullException.ThrowIfNull(message);
        title ??= Texts.Confirm;

        var context = new CustomDialogContext<bool>();
        var yesButton = CreateDialogButton(Texts.Yes, context, true, isDefault: false);
        yesButton.Classes.Add("Danger");
        var noButton = CreateDialogButton(Texts.No, context, false, isDefault: true);
        var content = CreateDialogContent(message, null, [yesButton, noButton], context, false);
        return ShowCustomDialogAsync(ownerWindow, title, content, context);
    }

    internal static Task<bool> ConfirmOpenHigherVersionDirectory(Window ownerWindow, string directoryPath,
        Version fileVersion, Version currentVersion)
    {
        static string Format(Version version) => "v" + (version.Revision <= 0 && version.Build >= 0
            ? version.ToString(3) : version.ToString());

        var icon = new PathIcon { Width = 14, Height = 14 };
        icon[!PathIcon.DataProperty] = new DynamicResourceExtension("icon_warning");
        icon[!PathIcon.ForegroundProperty] = new DynamicResourceExtension("color_text_on_accent");
        var badge = new Border
        {
            Width = 24, Height = 24, CornerRadius = new(12), Child = icon,
            Margin = new(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Top
        };
        badge[!Border.BackgroundProperty] = new DynamicResourceExtension("color_warning");
        var detail = new TextBlock { Text = Texts.ConfirmOpenHigherVersionFileDetail, TextWrapping = TextWrapping.Wrap };
        detail[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("color_text_secondary");
        var header = new StackPanel { Spacing = 4 };
        header.Children.Add(new TextBlock
        {
            Text = Texts.ConfirmOpenHigherVersionFileMessage, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap
        });
        header.Children.Add(detail);
        var grid = new Grid
        {
            ColumnDefinitions = new("Auto,*"), RowDefinitions = new("Auto,Auto,Auto"), ColumnSpacing = 12, RowSpacing = 6
        };
        void AddRow(int row, string label, string value, bool warn = false)
        {
            var caption = new TextBlock { Text = label };
            caption[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("color_text_secondary");
            var text = new SelectableTextBlock { Text = value, TextWrapping = TextWrapping.Wrap };
            if (warn)
            {
                text.FontWeight = FontWeight.SemiBold;
                text[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("color_warning");
            }
            Grid.SetRow(caption, row);
            Grid.SetRow(text, row);
            Grid.SetColumn(text, 1);
            grid.Children.Add(caption);
            grid.Children.Add(text);
        }
        AddRow(0, Texts.HigherVersionDirectoryLabel, directoryPath);
        AddRow(1, Texts.HigherVersionFileVersionLabel, Format(fileVersion), true);
        AddRow(2, Texts.HigherVersionCurrentVersionLabel, Format(currentVersion));
        var card = new Border { Child = grid, BorderThickness = new(1), CornerRadius = new(8), Padding = new(12, 10) };
        card[!Border.BackgroundProperty] = new DynamicResourceExtension("color_surface_2");
        card[!Border.BorderBrushProperty] = new DynamicResourceExtension("color_border");
        var body = new StackPanel { Spacing = 12, Children = { new DockPanel { Children = { badge, header } }, card } };
        var context = new CustomDialogContext<bool>();
        var proceed = CreateDialogButton(Texts.ContinueAnyway, context, true, isDefault: false);
        proceed.Classes.Add("Danger");
        var cancel = CreateDialogButton(Texts.Cancel, context, false, isDefault: true);
        return ShowCustomDialogAsync(ownerWindow, Texts.Warning,
            CreateDialogContent(body, null, [proceed, cancel], context, false), context);
    }

    internal static Task<bool> ConfirmRedownload(Window owner)
    {
        var context = new CustomDialogContext<bool>();
        var content = CreateDialogContent(Texts.ResumeIncompatible, null,
        [
            CreateDialogButton(Texts.ResumeAgain, context, true),
            CreateDialogButton(Texts.Later, context, false, isDefault: true)
        ], context, false);
        return ShowCustomDialogAsync(owner, Texts.Download, content, context);
    }

    internal static async Task Unlink(Window window, AddonNode dependent, Guid id, string name)
    {
        if (!dependent.IsValid) return;
        var mode = DependencyUnlinkMode.DirectOnly;
        if (AddonDependencyGraph.SyncSource(dependent, id) is { } source)
        {
            var context = new CustomDialogContext<DependencyUnlinkMode>();
            var message = string.Format(Texts.DependencyEdge, dependent.Name, name) + "\n\n"
                + string.Format(Texts.DependencyWarning, source.Name);
            var content = CreateDialogContent(message, null,
            [
                CreateDialogButton(Texts.DependencySource, context, DependencyUnlinkMode.RemoveFromSource),
                CreateDialogButton(Texts.DependencyLocal, context, DependencyUnlinkMode.DisableRefSyncAndRemove),
                CreateDialogButton(Texts.Cancel, context, mode, isDefault: true)
            ], context, mode);
            mode = await ShowCustomDialogAsync(window, Texts.DependencyUnlink, content, context);
            if (mode == DependencyUnlinkMode.DirectOnly || !dependent.IsValid ||
                AddonDependencyGraph.SyncSource(dependent, id) != source) return;
        }
        AddonDependencyGraph.UnlinkDependency(dependent, id, mode);
    }

    public static Task<SaveFailureChoice> GetSaveFailureChoice(Window owner, bool settings, Exception error)
    {
        var context = new CustomDialogContext<SaveFailureChoice>();
        var discard = CreateDialogButton(Texts.DiscardChanges, context, SaveFailureChoice.Discard);
        discard.Classes.Add("Danger");
        string message = settings ? Texts.SettingsSaveFailed : Texts.DirectorySaveFailed;
        var content = CreateDialogContent(message + "\n\n" + error.Message, null,
        [
            CreateDialogButton(Texts.Retry, context, SaveFailureChoice.Retry),
            CreateDialogButton(Texts.Cancel, context, SaveFailureChoice.Cancel, isDefault: true),
            discard,
        ], context, SaveFailureChoice.Cancel);
        return ShowCustomDialogAsync(owner, Texts.Error, content, context);
    }

    internal static Task<bool> RequestPushElevation(Window owner)
    {
        var context = new CustomDialogContext<bool>();
        var help = new Button { Content = Texts.DeveloperModeHelp };
        help.Click += (_, _) =>
        {
            string locale = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh"
                ? "zh-cn" : "en-us";
            Utils.OpenWebsite($"https://learn.microsoft.com/{locale}/windows/advanced-settings/developer-mode");
        };
        var content = CreateDialogContent(Texts.PushPermissionDenied, help,
        [
            CreateDialogButton(Texts.RestartAsAdministrator, context, true),
            CreateDialogButton(Texts.Cancel, context, false, isDefault: true),
        ], context, false);
        return ShowCustomDialogAsync(owner, Texts.PushErrorMessage, content, context);
    }

    public static Task<bool> ConfirmAction(
        Window ownerWindow, string message, string primaryButtonText,
        string cancelButtonText, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(ownerWindow);
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(primaryButtonText);
        ArgumentNullException.ThrowIfNull(cancelButtonText);
        title ??= Texts.Confirm;

        var context = new CustomDialogContext<bool>();
        var content = CreateDialogContent(message, null,
        [
            CreateDialogButton(primaryButtonText, context, true, isDefault: true),
            CreateDialogButton(cancelButtonText, context, false),
        ], context, false);
        return ShowCustomDialogAsync(ownerWindow, title, content, context);
    }

    // Ursa 1.15.1 MessageBox has no custom button texts (only
    // OK/OKCancel/YesNo/YesNoCancel), so Skip/SkipAll/Abort are shown as
    // custom content in an Ursa Dialog window instead. Skip stays the
    // default (Enter) button, and Esc / closing the window also yields
    // Skip, matching the old dialog's fall-through result.
    public static Task<OperationInterruptReply> GetOperationInterruptReply(Window ownerWindow, string message, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(ownerWindow);
        ArgumentNullException.ThrowIfNull(message);
        title ??= Texts.Error;

        var context = new CustomDialogContext<OperationInterruptReply>();
        var content = CreateDialogContent(message, null,
        [
            CreateDialogButton(Texts.Skip, context, OperationInterruptReply.Skip, isDefault: true),
            CreateDialogButton(Texts.SkipAll, context, OperationInterruptReply.SkipAll),
            CreateDialogButton(Texts.Abort, context, OperationInterruptReply.Abort),
        ], context, OperationInterruptReply.Skip);
        return ShowCustomDialogAsync(ownerWindow, title, content, context);
    }

    public static Task<OperationInterruptReply> GetOperationInterruptReply(Window ownerWindow, Exception exception, string? message = null, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(ownerWindow);
        ArgumentNullException.ThrowIfNull(exception);

        return GetOperationInterruptReply(ownerWindow, CombineMessageAndException(message, exception), title);
    }

    public static Task ShowError(Window ownerWindow, string message, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(ownerWindow);
        ArgumentNullException.ThrowIfNull(message);
        title ??= Texts.Error;

        return MessageBox.ShowAsync(ownerWindow, message, title,
            MessageBoxIcon.Error, MessageBoxButton.OK);
    }

    public static Task ShowException(Window ownerWindow, Exception exception, string? message = null, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(ownerWindow);
        ArgumentNullException.ThrowIfNull(exception);

        string details = exception.ToString();
        string summary = ExceptionExplanations.Summary(exception);
        string reason = ObjectExplanationManager.Default.Get(exception, ExceptionExplanationScene.Notice);
        if (reason == summary || reason == details) reason = Texts.ExceptionOccurMessage;
        var body = new StackPanel { Spacing = 8 };
        if (!string.IsNullOrWhiteSpace(message))
            body.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new SelectableTextBlock { Text = reason, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new TextBlock
        {
            Text = $"{exception.GetType().Name}: {summary}",
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1
        });
        body.Children.Add(new SelectableTextBlock
        {
            Text = Texts.ExceptionLogHint.FormatNoThrow(App.GetLogDirectoryPath()),
            TextWrapping = TextWrapping.Wrap
        });

        var expander = new Expander
        {
            Header = Texts.Details,
            IsExpanded = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = new ScrollViewer
            {
                MaxHeight = 180,
                Content = new SelectableTextBlock { Text = details, TextWrapping = TextWrapping.Wrap }
            }
        };
        var copy = new Button { Content = Texts.CopyErrorDetails };
        copy.Click += async (_, _) =>
        {
            try
            {
                var clipboard = TopLevel.GetTopLevel(ownerWindow)?.Clipboard;
                if (clipboard == null)
                {
                    copy.Content = Texts.CopyErrorDetailsFailed;
                    return;
                }
                await clipboard.SetTextAsync(details);
                copy.Content = Texts.ErrorDetailsCopied;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Could not copy error details.");
                copy.Content = Texts.CopyErrorDetailsFailed;
            }
        };
        var context = new CustomDialogContext<bool>();
        var content = CreateDialogContent(new ScrollViewer { Content = body, MaxHeight = 240 }, expander,
            [copy, CreateDialogButton(Texts.Ok, context, true, isDefault: true)], context, false);
        return ShowCustomDialogAsync(ownerWindow, title ?? Texts.Error, content, context);
    }

    // An event handler can fail while its window is closing or the dialog itself is unavailable.
    internal static async Task ReportEventError(Control source, Exception error, string? message = null,
        [System.Runtime.CompilerServices.CallerMemberName] string handler = "")
    {
        Log.Error(error, "Failed to handle {Handler} on {Control}.", handler, source.GetType().Name);
        try
        {
            if (TopLevel.GetTopLevel(source) is Window { IsVisible: true } owner)
                await ShowException(owner, error, message);
        }
        catch (Exception ex) { Log.Error(ex, "Could not display the error in {Handler}.", handler); }
    }

    public static Task ShowInfo(Window ownerWindow, string message, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(ownerWindow);
        ArgumentNullException.ThrowIfNull(message);
        title ??= "";

        return MessageBox.ShowAsync(ownerWindow, message, title,
            MessageBoxIcon.None, MessageBoxButton.OK);
    }

    // Ursa 1.15.1 MessageBox has no input field, so the text box and
    // OK/Cancel buttons are custom content in an Ursa Dialog window.
    // Enter accepts (OK), Esc / closing the window cancels (null), and
    // the input starts focused with its default value selected.
    public static Task<string?> Input(Window ownerWindow, string message, string title, string defaultValue = "")
    {
        ArgumentNullException.ThrowIfNull(ownerWindow);
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(defaultValue);

        var context = new CustomDialogContext<string?>();
        var textBox = new TextBox { Text = defaultValue };
        textBox.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                context.CloseWith(textBox.Text ?? "");
            }
        }, RoutingStrategies.Tunnel);
        var content = CreateDialogContent(message, textBox,
        [
            CreateDialogButton(Texts.Ok, context, () => textBox.Text ?? "", isDefault: true),
            CreateDialogButton(Texts.Cancel, context, (string?)null),
        ], context, null, () =>
        {
            textBox.Focus();
            textBox.SelectAll();
        });
        return ShowCustomDialogAsync(ownerWindow, title, content, context);
    }

    internal static async Task ShowUpdateFailure(Window owner, string reason)
    {
        var icon = new PathIcon { Width = 14, Height = 14 };
        icon[!PathIcon.DataProperty] = new DynamicResourceExtension("icon_dismiss");
        icon[!PathIcon.ForegroundProperty] = new DynamicResourceExtension("color_text_on_accent");
        var badge = new Border
        {
            Width = 24, Height = 24, CornerRadius = new Avalonia.CornerRadius(12),
            Child = icon, Margin = new Avalonia.Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Top
        };
        badge[!Border.BackgroundProperty] = new DynamicResourceExtension("color_danger");
        var body = new DockPanel();
        body.Children.Add(badge);
        body.Children.Add(new TextBlock { Text = reason, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        var context = new CustomDialogContext<bool>();
        var content = CreateDialogContent(body, null,
        [
            CreateDialogButton(Texts.OpenReleasesPage, context, true),
            CreateDialogButton(Texts.Close, context, false, isDefault: true),
        ], context, false);
        if (await ShowCustomDialogAsync(owner, Texts.FailedToGetLatestVersion, content, context))
            Utils.OpenWebsite(AppGlobal.GithubReleasesUrl);
    }

    // Workshop update summary prompt (#52): lists the first 10 items with
    // an available update plus the total count. Later is the default
    // (Enter/focus) button so a stray Enter cannot start downloads, and
    // Esc / closing the window also yields Later (the enum default).
    public static Task<WorkshopUpdatePromptReply> GetWorkshopUpdatePromptReply(Window ownerWindow, IReadOnlyList<string> itemNames)
    {
        ArgumentNullException.ThrowIfNull(ownerWindow);
        ArgumentNullException.ThrowIfNull(itemNames);

        // Count line, then one hanging-indent row per item (bullet column
        // 16 wide, wrapped names stay aligned under the name, not the
        // bullet), then the overflow line as a caption.
        var body = new StackPanel();
        var countLine = new TextBlock
        {
            Text = Texts.WorkshopUpdatesAvailableMessage.FormatNoThrow(itemNames.Count),
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Margin = new Avalonia.Thickness(0, 0, 0, 8),
        };
        countLine[!TextBlock.FontSizeProperty] = new DynamicResourceExtension("font_body");
        body.Children.Add(countLine);
        var itemList = new StackPanel { Spacing = 2 };
        foreach (string name in itemNames.Take(10))
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("16,*") };
            row.Children.Add(new TextBlock { Text = "•", LineHeight = 20 });
            var nameBlock = new TextBlock
            {
                Text = name,
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                LineHeight = 20,
            };
            Grid.SetColumn(nameBlock, 1);
            row.Children.Add(nameBlock);
            itemList.Children.Add(row);
        }
        body.Children.Add(itemList);
        if (itemNames.Count > 10)
        {
            var moreLine = new TextBlock
            {
                Text = Texts.WorkshopUpdatesMoreMessage.FormatNoThrow(itemNames.Count),
                Margin = new Avalonia.Thickness(16, 4, 0, 0),
            };
            moreLine.Classes.Add("Caption");
            body.Children.Add(moreLine);
        }

        var context = new CustomDialogContext<WorkshopUpdatePromptReply>();
        var content = CreateDialogContent(body, null,
        [
            CreateDialogButton(Texts.UpdateAll, context, WorkshopUpdatePromptReply.UpdateAll),
            CreateDialogButton(Texts.Later, context, WorkshopUpdatePromptReply.Later, isDefault: true),
            CreateDialogButton(Texts.IgnoreThisVersion, context, WorkshopUpdatePromptReply.IgnoreThisVersion),
        ], context, WorkshopUpdatePromptReply.Later);
        return ShowCustomDialogAsync(ownerWindow, Texts.WorkshopUpdatesAvailable, content, context);
    }

    // Result plumbing for Ursa custom dialogs (verified against the
    // shipped Irihi.Ursa 1.15.1 package): Dialog.ShowCustomModal wraps
    // the content in a DialogWindow whose DataContext is this context;
    // the window subscribes to IDialogContext.RequestClose and closes
    // with the event argument as the ShowDialog result. Closing the
    // window directly yields default(TResult).
    private sealed class CustomDialogContext<TResult> : IDialogContext
    {
        private bool _closed;

        public event EventHandler<object>? RequestClose;

        public void Close() => CloseWith(default!);

        public void CloseWith(TResult result)
        {
            if (_closed)
            {
                return;
            }
            _closed = true;
            RequestClose?.Invoke(this, result!);
        }
    }

    private static async Task<TResult> ShowCustomDialogAsync<TResult>(
        Window ownerWindow, string title, Control content, CustomDialogContext<TResult> context)
    {
        // ShowCustomModal is annotated Task<TResult?>; a null result is
        // only possible when TResult itself is nullable (Input cancel).
        return (await Dialog.ShowCustomAsync<TResult>(content, context, ownerWindow, new DialogOptions
        {
            Title = title,
            StartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskBar = false,
            CanResize = false,
            IsCloseButtonVisible = true,
        }))!;
    }

    private static Button CreateDialogButton<TResult>(
        string text, CustomDialogContext<TResult> context, TResult result, bool isDefault = false)
    {
        return CreateDialogButton(text, context, () => result, isDefault);
    }

    private static Button CreateDialogButton<TResult>(
        string text, CustomDialogContext<TResult> context, Func<TResult> result, bool isDefault = false)
    {
        var button = new Button
        {
            Content = text,
            MinWidth = 80,
            MinHeight = 32,
            // Same radius for every dialog button: plain buttons would
            // otherwise keep the Semi default (3) next to the Primary
            // default button's 8. Set on the Button because the template
            // presenter binds its CornerRadius to this value.
            CornerRadius = new Avalonia.CornerRadius(8),
            IsDefault = isDefault,
        };
        if (isDefault)
        {
            button.Classes.Add("Primary");
        }
        button.Click += (_, _) => context.CloseWith(result());
        return button;
    }

    private static Control CreateDialogContent<TResult>(
        string message, Control? extra, IReadOnlyList<Button> buttons,
        CustomDialogContext<TResult> context, TResult escapeResult, Action? onLoaded = null)
    {
        return CreateDialogContent(new TextBlock
        {
            Text = message,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        }, extra, buttons, context, escapeResult, onLoaded);
    }

    private static Control CreateDialogContent<TResult>(
        Control body, Control? extra, IReadOnlyList<Button> buttons,
        CustomDialogContext<TResult> context, TResult escapeResult, Action? onLoaded = null)
    {
        // Ursa's CustomDialogWindow template overlays its title bar on the
        // content (content starts at y=0, title at Margin 24,24), so the
        // top margin reserves the title height: 24 title offset + ~20
        // title line + 12 gap. Sides/bottom 24 align with the title,
        // close button and MessageBox footer.
        var panel = new StackPanel
        {
            Margin = new Avalonia.Thickness(24, 56, 24, 24),
            Spacing = 16,
            MinWidth = 320,
            MaxWidth = 520,
        };
        panel.Children.Add(body);
        if (extra is not null)
        {
            panel.Children.Add(extra);
        }
        var buttonRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
        };
        foreach (var button in buttons)
        {
            buttonRow.Children.Add(button);
        }
        panel.Children.Add(buttonRow);
        panel.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                context.CloseWith(escapeResult);
            }
        };
        panel.Loaded += (_, _) =>
        {
            if (onLoaded is not null)
            {
                onLoaded();
            }
            else
            {
                buttons.FirstOrDefault(button => button.IsDefault)?.Focus();
            }
        };
        return panel;
    }

    private static string CombineMessageAndException(string? message, Exception exception)
    {
        string exceptionMessage = ObjectExplanationManager.Default.Get(exception);
        return string.IsNullOrEmpty(message) ? exceptionMessage : message + '\n' + exceptionMessage;
    }
}

public abstract class FileSystemPickerOptions
{
    public string? Title { get; set; } = null;

    public string? StartDirectoryPath { get; set; } = null;

    public string? SuggestedFileName { get; set; } = null;
}

public class ChooseDirectoryOptions : FileSystemPickerOptions
{

}

public class ChooseFileOptions : FileSystemPickerOptions
{
    public IReadOnlyList<string>? FilePatterns { get; set; } = null; 
}

public class SaveFileOptions : FileSystemPickerOptions
{
    public IReadOnlyList<string>? FilePatterns { get; set; } = null;

    public string? DefaultFileExtension { get; set; } = null;
}
