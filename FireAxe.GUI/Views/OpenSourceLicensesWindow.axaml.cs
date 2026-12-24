using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using FireAxe.Resources;
using System;
using System.IO;

namespace FireAxe.Views;

public partial class OpenSourceLicensesWindow : Window
{
    public OpenSourceLicensesWindow()
    {
        InitializeComponent();
        Components.SelectionChanged += (_, _) =>
        {
            CopyStatus.Text = "";
            LicenseText.Text = Components.SelectedIndex switch
            {
                0 => Read("Apache-2.0.txt"),
                1 => Read("LGPL-RELINKING.md") + Environment.NewLine + Read("NOTICE.txt"),
                2 => Read("LGPL-2.1.txt"),
                _ => Read("NOTICE.txt")
            };
            LicenseText.CaretIndex = 0;
        };
        Components.SelectedIndex = 0;
    }

    private static string Read(string name)
    {
        using var reader = new StreamReader(AppGlobal.OpenExportedAsset(name));
        return reader.ReadToEnd();
    }

    private async void Copy(object? sender, RoutedEventArgs args)
    {
        try
        {
            if (Clipboard is not { } clipboard) throw new InvalidOperationException();
            await clipboard.SetTextAsync(LicenseText.Text ?? "");
            CopyStatus.Text = Texts.LicenseCopied;
        }
        catch (Exception) { CopyStatus.Text = Texts.LicenseCopyFailed; }
    }
}
