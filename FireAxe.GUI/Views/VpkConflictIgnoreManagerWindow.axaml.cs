using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using FireAxe.Resources;
using FireAxe.ViewModels;
using ReactiveUI;
using ReactiveUI.Avalonia;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;

namespace FireAxe.Views;

public partial class VpkConflictIgnoreManagerWindow : ReactiveWindow<VpkConflictIgnoreManagerViewModel>
{
    public VpkConflictIgnoreManagerWindow()
    {
        InitializeComponent();
        Activated += (_, _) => ViewModel?.Refresh();
        this.WhenActivated((MultipleDisposable _) => { });
        this.RegisterViewModelConnection((vm, disposables) =>
            vm.RegisterInvalidHandler(Close).DisposeWith(disposables));
    }

    private async void AddMods(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        var picker = new AddonNodePickerWindow
        {
            Title = Texts.ConflictIgnoreAddMods,
            DataContext = new AddonNodePickerViewModel(vm.Root)
        };
        var selection = await picker.ShowDialog<IReadOnlyList<AddonNode>>(this);
        if (selection != null && vm.IsValid) vm.SetIgnored(selection.OfType<VpkAddon>(), true);
    }

    private async void RestoreAll(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && await CommonMessageBoxes.Confirm(this, Texts.ConflictIgnoreConfirm) && vm.IsValid)
            vm.SetIgnored(vm.Rows.Select(row => row.Addon), false);
    }

    private async void ClearRules(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && await CommonMessageBoxes.Confirm(this, Texts.ConflictIgnoreClearConfirm) && vm.IsValid)
            vm.Settings.CustomVpkConflictIgnoreRules = [];
    }

    private static readonly FilePickerFileType TextFile = new("*.txt") { Patterns = ["*.txt"] };

    private async void Import(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new() { AllowMultiple = true, FileTypeFilter = [TextFile] });
            foreach (var file in files)
            {
                using var reader = new StreamReader(await file.OpenReadAsync());
                var text = await reader.ReadToEndAsync();
                if (vm.IsValid) vm.AddRules(text.Split(['\r', '\n']));
            }
        }
        catch (Exception ex) { await CommonMessageBoxes.ShowException(this, ex); }
    }

    private async void Export(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new()
            {
                SuggestedFileName = "conflict-rules.txt", DefaultExtension = "txt", FileTypeChoices = [TextFile]
            });
            if (file == null) return;
            await using var stream = await file.OpenWriteAsync();
            if (stream.CanSeek) stream.SetLength(0);
            await using var writer = new StreamWriter(stream);
            foreach (var rule in vm.Settings.CustomVpkConflictIgnoreRules) await writer.WriteLineAsync(rule);
        }
        catch (Exception ex) { await CommonMessageBoxes.ShowException(this, ex); }
    }
}
