using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.VisualTree;
using Avalonia.Interactivity;
using FireAxe.ViewModels;

namespace FireAxe.Views;

public partial class DeploymentPreviewView : UserControl
{
    public DeploymentPreviewView() => InitializeComponent();

    private void ToggleRow(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) != null) return;
        if (sender is Grid { DataContext: DeploymentEntryRow row }) row.ToggleExpand();
    }

    private async void Copy(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: DeploymentEntryRow { Target: { } path } }
            || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        try { await clipboard.SetTextAsync(path); }
        catch (Exception ex) { Serilog.Log.Warning(ex, "Cannot copy deployment path"); }
    }

    private async void Refresh(object? sender, RoutedEventArgs e)
    {
        if (DataContext is DeploymentViewModel model) await model.RefreshAsync();
    }
}

public sealed class DeploymentPathText : TextBlock
{
    public DeploymentPathText()
    {
        DataContextChanged += (_, _) => UpdatePath();
        SizeChanged += (_, _) => UpdatePath();
    }

    private void UpdatePath()
    {
        if (DataContext is not DeploymentEntryRow { Target: { } path } || Bounds.Width <= 0)
        {
            Text = "";
            return;
        }
        var face = new Typeface(FontFamily, FontStyle, FontWeight);
        Text = Fit(path, s => new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection,
            face, FontSize, Foreground).Width <= Bounds.Width);
    }

    public static string Fit(string path, Func<string, bool> fits)
    {
        if (fits(path)) return path;
        int low = 0, high = path.Length - 1;
        string best = "…";
        while (low <= high)
        {
            int keep = (low + high) / 2;
            int head = Math.Min(keep / 3, 16);
            var candidate = path[..head] + "…" + path[(path.Length - keep + head)..];
            if (fits(candidate))
            {
                best = candidate;
                low = keep + 1;
            }
            else high = keep - 1;
        }
        return best;
    }
}
