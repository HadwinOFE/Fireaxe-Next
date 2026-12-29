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

    internal static Task<ZipNameSelection?> ChooseZipName(Window owner, ZipNamePrompt prompt)
    {
        var context = new CustomDialogContext<ZipNameSelection?>();
        var encoding = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = prompt.Options.Select(item => item.Label).ToArray(),
            SelectedIndex = 0
        };
        Avalonia.Automation.AutomationProperties.SetName(encoding, Texts.ZipNameEncoding);
        var preview = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, Text = prompt.Options[0].Path };
        encoding.SelectionChanged += (_, _) =>
        {
            if (encoding.SelectedIndex >= 0) preview.Text = prompt.Options[encoding.SelectedIndex].Path;
        };
        var reuse = new CheckBox { IsChecked = true, Content = new TextBlock { Text = Texts.ZipReuseEncoding, TextWrapping = TextWrapping.Wrap } };
        var content = new StackPanel { Spacing = 10, Children = { encoding, preview, reuse } };
        var proceed = CreateDialogButton(Texts.Confirm, context,
            () => new ZipNameSelection(prompt.Options[encoding.SelectedIndex].CodePage, reuse.IsChecked == true),
            isDefault: true);
        var cancel = CreateDialogButton(Texts.Cancel, context, (ZipNameSelection?)null, isCancel: true);
        return ShowCustomDialogAsync(owner, Texts.ZipNameEncoding,
            CreateDialogContent(owner, FireAxeDialogSemantic.Confirm, Texts.ZipNameHint.FormatNoThrow(prompt.Archive),
                content, [proceed, cancel], context, null), context);
    }

    public static Task<bool> Confirm(Window ownerWindow, string message, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(ownerWindow);
        ArgumentNullException.ThrowIfNull(message);
        title ??= Texts.Confirm;

        var context = new CustomDialogContext<bool>();
        var yesButton = CreateDialogButton(Texts.Yes, context, true, isDefault: true, role: DialogButtonRole.Primary);
        var noButton = CreateDialogButton(Texts.No, context, false, isCancel: true);
        var content = CreateDialogContent(ownerWindow, FireAxeDialogSemantic.Confirm, message, null, [yesButton, noButton], context, false);
        return ShowCustomDialogAsync(ownerWindow, title, content, context);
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
        var yesButton = CreateDialogButton(Texts.Yes, context, true, isDefault: false, role: DialogButtonRole.Danger);
        var noButton = CreateDialogButton(Texts.No, context, false, isDefault: true, isCancel: true, role: DialogButtonRole.Primary);
        var content = CreateDialogContent(ownerWindow, FireAxeDialogSemantic.Danger, message, null, [yesButton, noButton], context, false);
        return ShowCustomDialogAsync(ownerWindow, title, content, context);
    }

    internal static Task<bool> ConfirmOpenHigherVersionDirectory(Window ownerWindow, string directoryPath,
        Version fileVersion, Version currentVersion)
    {
        static string Format(Version version) => "v" + (version.Revision <= 0 && version.Build >= 0
            ? version.ToString(3) : version.ToString());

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
        var context = new CustomDialogContext<bool>();
        var proceed = CreateDialogButton(Texts.ContinueAnyway, context, true, isDefault: false, role: DialogButtonRole.Danger);
        var cancel = CreateDialogButton(Texts.Cancel, context, false, isDefault: true, isCancel: true, role: DialogButtonRole.Primary);
        return ShowCustomDialogAsync(ownerWindow, Texts.Warning,
            CreateDialogContent(ownerWindow, FireAxeDialogSemantic.Warning, header, card, [proceed, cancel], context, false), context);
    }

    internal static Task<bool> ConfirmRedownload(Window owner)
    {
        var context = new CustomDialogContext<bool>();
        var content = CreateDialogContent(owner, FireAxeDialogSemantic.Confirm, Texts.ResumeIncompatible, null,
        [
            CreateDialogButton(Texts.ResumeAgain, context, true),
            CreateDialogButton(Texts.Later, context, false, isDefault: true, isCancel: true, role: DialogButtonRole.Primary)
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
            var content = CreateDialogContent(window, FireAxeDialogSemantic.Warning, message, null,
            [
                CreateDialogButton(Texts.DependencySource, context, DependencyUnlinkMode.RemoveFromSource),
                CreateDialogButton(Texts.DependencyLocal, context, DependencyUnlinkMode.DisableRefSyncAndRemove),
                CreateDialogButton(Texts.Cancel, context, mode, isDefault: true, isCancel: true, role: DialogButtonRole.Primary)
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
        var discard = CreateDialogButton(Texts.DiscardChanges, context, SaveFailureChoice.Discard, role: DialogButtonRole.Danger);
        string message = settings ? Texts.SettingsSaveFailed : Texts.DirectorySaveFailed;
        var content = CreateDialogContent(owner, FireAxeDialogSemantic.Error, message + "\n\n" + error.Message, null,
        [
            CreateDialogButton(Texts.Retry, context, SaveFailureChoice.Retry),
            CreateDialogButton(Texts.Cancel, context, SaveFailureChoice.Cancel, isDefault: true, isCancel: true, role: DialogButtonRole.Primary),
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
        var content = CreateDialogContent(owner, FireAxeDialogSemantic.Warning, Texts.PushPermissionDenied, help,
        [
            CreateDialogButton(Texts.RestartAsAdministrator, context, true),
            CreateDialogButton(Texts.Cancel, context, false, isDefault: true, isCancel: true, role: DialogButtonRole.Primary),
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
        var content = CreateDialogContent(ownerWindow, FireAxeDialogSemantic.Confirm, message, null,
        [
            CreateDialogButton(primaryButtonText, context, true, isDefault: true, role: DialogButtonRole.Primary),
            CreateDialogButton(cancelButtonText, context, false, isCancel: true),
        ], context, false);
        return ShowCustomDialogAsync(ownerWindow, title, content, context);
    }

    public static Task<OperationInterruptReply> GetOperationInterruptReply(Window ownerWindow, string message, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(ownerWindow);
        ArgumentNullException.ThrowIfNull(message);
        title ??= Texts.Error;

        var context = new CustomDialogContext<OperationInterruptReply>();
        var content = CreateDialogContent(ownerWindow, FireAxeDialogSemantic.Error, message, null,
        [
            CreateDialogButton(Texts.Skip, context, OperationInterruptReply.Skip, isDefault: true, role: DialogButtonRole.Primary),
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

        var context = new CustomDialogContext<bool>();
        var ok = CreateDialogButton(Texts.Ok, context, true, isDefault: true, isCancel: true, role: DialogButtonRole.Primary);
        var content = CreateDialogContent(ownerWindow, FireAxeDialogSemantic.Error, message, null, [ok], context, false);
        return ShowCustomDialogAsync(ownerWindow, title, content, context);
    }

    public static Task ShowWarning(Window ownerWindow, string message, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(ownerWindow);
        ArgumentNullException.ThrowIfNull(message);
        title ??= Texts.Warning;

        var context = new CustomDialogContext<bool>();
        var ok = CreateDialogButton(Texts.Ok, context, true, isDefault: true, isCancel: true, role: DialogButtonRole.Primary);
        var content = CreateDialogContent(ownerWindow, FireAxeDialogSemantic.Warning, message, null, [ok], context, false);
        return ShowCustomDialogAsync(ownerWindow, title, content, context);
    }

    public static Task ShowSuccess(Window ownerWindow, string message, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(ownerWindow);
        ArgumentNullException.ThrowIfNull(message);
        title ??= "FireAxe Next";

        var context = new CustomDialogContext<bool>();
        var ok = CreateDialogButton(Texts.Ok, context, true, isDefault: true, isCancel: true, role: DialogButtonRole.Primary);
        var content = CreateDialogContent(ownerWindow, FireAxeDialogSemantic.Success, message, null, [ok], context, false);
        return ShowCustomDialogAsync(ownerWindow, title, content, context);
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
        var content = CreateDialogContent(ownerWindow, FireAxeDialogSemantic.Exception, body, expander,
            [copy, CreateDialogButton(Texts.Ok, context, true, isDefault: true, isCancel: true, role: DialogButtonRole.Primary)], context, false);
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
        title ??= "FireAxe Next";

        var context = new CustomDialogContext<bool>();
        var ok = CreateDialogButton(Texts.Ok, context, true, isDefault: true, isCancel: true, role: DialogButtonRole.Primary);
        var content = CreateDialogContent(ownerWindow, FireAxeDialogSemantic.Info, message, null, [ok], context, false);
        return ShowCustomDialogAsync(ownerWindow, title, content, context);
    }

    // Ursa Dialog input prompt: Enter accepts (OK), Esc / closing cancels (null),
    // and the input starts focused with its default value selected.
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
        var content = CreateDialogContent(ownerWindow, FireAxeDialogSemantic.Confirm, message, textBox,
        [
            CreateDialogButton(Texts.Ok, context, () => textBox.Text ?? "", isDefault: true, role: DialogButtonRole.Primary),
            CreateDialogButton(Texts.Cancel, context, (string?)null, isCancel: true),
        ], context, null, () =>
        {
            textBox.Focus();
            textBox.SelectAll();
        });
        return ShowCustomDialogAsync(ownerWindow, title, content, context);
    }

    internal static async Task ShowUpdateFailure(Window owner, string reason)
    {
        var context = new CustomDialogContext<bool>();
        var content = CreateDialogContent(owner, FireAxeDialogSemantic.Error, reason, null,
        [
            CreateDialogButton(Texts.OpenReleasesPage, context, true),
            CreateDialogButton(Texts.Close, context, false, isDefault: true, isCancel: true, role: DialogButtonRole.Primary),
        ], context, false);
        if (await ShowCustomDialogAsync(owner, Texts.FailedToGetLatestVersion, content, context))
            Utils.OpenWebsite(AppGlobal.GithubReleasesUrl);
    }

    public static Task<bool> ConfirmAutoDetectWorkshopLink(Window owner, string link)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(link);

        var linkCard = new Border
        {
            CornerRadius = new Avalonia.CornerRadius(8),
            Padding = new Avalonia.Thickness(10),
            Child = new ScrollViewer
            {
                MaxHeight = 160,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                Content = new SelectableTextBlock { Name = "linkText", Text = link, TextWrapping = TextWrapping.Wrap }
            }
        };
        linkCard[!Border.BackgroundProperty] = new DynamicResourceExtension("color_surface_3");

        var context = new CustomDialogContext<bool>();
        var cancel = CreateDialogButton(Texts.Cancel, context, false, isCancel: true);
        var create = CreateDialogButton(Texts.Create, context, true, isDefault: true, role: DialogButtonRole.Primary);
        var content = CreateDialogContent(owner, FireAxeDialogSemantic.Confirm,
            Texts.AutoDetectWorkshopItemLinkDialogMessage, linkCard, [cancel, create], context, false,
            iconResourceKey: "icon_steam");
        return ShowCustomDialogAsync(owner, Texts.WorkshopLinkDetected, content, context);
    }

    public static Task<WorkshopUpdatePromptReply> GetWorkshopUpdatePromptReply(Window ownerWindow, IReadOnlyList<string> itemNames)
    {
        ArgumentNullException.ThrowIfNull(ownerWindow);
        ArgumentNullException.ThrowIfNull(itemNames);

        return new WorkshopUpdatePromptWindow(itemNames).ShowDialog<WorkshopUpdatePromptReply>(ownerWindow);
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

    private enum DialogButtonRole
    {
        Secondary,
        Primary,
        Danger,
        Ghost
    }

    private static Button CreateDialogButton<TResult>(
        string text, CustomDialogContext<TResult> context, TResult result,
        bool isDefault = false, bool isCancel = false, DialogButtonRole? role = null)
    {
        return CreateDialogButton(text, context, () => result, isDefault, isCancel, role);
    }

    private static Button CreateDialogButton<TResult>(
        string text, CustomDialogContext<TResult> context, Func<TResult> result,
        bool isDefault = false, bool isCancel = false, DialogButtonRole? role = null)
    {
        var button = new Button
        {
            Content = text,
            MinWidth = 80,
            MinHeight = 32,
            CornerRadius = new Avalonia.CornerRadius(8),
            IsDefault = isDefault,
            IsCancel = isCancel,
        };
        var resolvedRole = role ?? (isDefault ? DialogButtonRole.Primary : DialogButtonRole.Secondary);
        switch (resolvedRole)
        {
            case DialogButtonRole.Primary:
                button.Classes.Add("Primary");
                break;
            case DialogButtonRole.Danger:
                button.Classes.Add("Danger");
                break;
            case DialogButtonRole.Ghost:
                button.Classes.Add("Ghost");
                break;
        }
        button.Click += (_, _) => context.CloseWith(result());
        return button;
    }

    private static Control CreateDialogContent<TResult>(
        Window ownerWindow, FireAxeDialogSemantic semantic, string message, Control? extra,
        IReadOnlyList<Button> buttons, CustomDialogContext<TResult> context, TResult escapeResult,
        Action? onLoaded = null, string? iconResourceKey = null)
    {
        var body = new SelectableTextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center
        };
        return CreateDialogContent(ownerWindow, semantic, body, extra, buttons, context, escapeResult, onLoaded, iconResourceKey);
    }

    private static Control CreateDialogContent<TResult>(
        Window ownerWindow, FireAxeDialogSemantic semantic, Control body, Control? extra,
        IReadOnlyList<Button> buttons, CustomDialogContext<TResult> context, TResult escapeResult,
        Action? onLoaded = null, string? iconResourceKey = null)
    {
        var dialogContent = new FireAxeDialogContent(semantic, body, extra, buttons,
            () => context.CloseWith(escapeResult), onLoaded, iconResourceKey);
        if (ownerWindow.Screens.ScreenFromWindow(ownerWindow) is { } screen)
        {
            double scale = double.IsFinite(screen.Scaling) && screen.Scaling > 0 ? screen.Scaling : 1;
            var area = screen.WorkingArea;
            dialogContent.ApplyWorkAreaBounds(area.Width / scale, area.Height / scale);
        }
        return dialogContent;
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
