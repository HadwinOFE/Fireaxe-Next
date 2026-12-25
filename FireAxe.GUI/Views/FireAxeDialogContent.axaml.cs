using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using System;
using System.Collections.Generic;
using System.Linq;

namespace FireAxe.Views;

public enum FireAxeDialogSemantic
{
    Info,
    Success,
    Warning,
    Error,
    Confirm,
    Danger,
    Exception
}

public partial class FireAxeDialogContent : UserControl
{
    private readonly Action? _onEscape;
    private readonly Action? _onLoaded;
    private readonly IReadOnlyList<Button> _buttons;

    public FireAxeDialogContent()
    {
        InitializeComponent();
        _buttons = [];
    }

    public FireAxeDialogContent(
        FireAxeDialogSemantic semantic,
        Control body,
        Control? extra,
        IReadOnlyList<Button> buttons,
        Action? onEscape = null,
        Action? onLoaded = null,
        string? iconResourceKey = null)
    {
        InitializeComponent();
        _buttons = buttons;
        _onEscape = onEscape;
        _onLoaded = onLoaded;

        ApplySemantic(semantic, iconResourceKey);
        BodyHost.Content = body;
        if (extra is not null)
        {
            ExtraHost.Content = extra;
            ExtraHost.IsVisible = true;
        }
        else
        {
            ExtraHost.IsVisible = false;
        }

        foreach (var button in buttons)
        {
            button.Classes.Add("DialogFooterButton");
            FooterPanel.Children.Add(button);
        }

        KeyDown += OnDialogKeyDown;
        Loaded += OnDialogLoaded;
    }

    public void ApplyWorkAreaBounds(double availableDipWidth, double availableDipHeight)
    {
        if (double.IsFinite(availableDipWidth) && availableDipWidth > 0)
        {
            double maxW = Math.Clamp(availableDipWidth - 64, 220, 520);
            RootGrid.MaxWidth = maxW;
            RootGrid.MinWidth = Math.Min(320, Math.Max(180, maxW));
        }
        if (double.IsFinite(availableDipHeight) && availableDipHeight > 0)
        {
            BodyScrollViewer.MaxHeight = Math.Clamp(availableDipHeight - 160, 72, 400);
        }
    }

    private void ApplySemantic(FireAxeDialogSemantic semantic, string? iconResourceKey)
    {
        (string bgKey, string fgKey, string defaultIconKey) = semantic switch
        {
            FireAxeDialogSemantic.Success => ("color_success_subtle", "color_success", "icon_enabled"),
            FireAxeDialogSemantic.Warning => ("color_warning_subtle", "color_warning", "icon_warning"),
            FireAxeDialogSemantic.Error => ("color_danger_subtle", "color_danger", "icon_dismiss"),
            FireAxeDialogSemantic.Danger => ("color_danger_subtle", "color_danger", "icon_warning"),
            FireAxeDialogSemantic.Exception => ("color_danger_subtle", "color_danger", "icon_dismiss"),
            FireAxeDialogSemantic.Confirm => ("color_accent_subtle", "color_accent", "icon_question"),
            _ => ("color_accent_subtle", "color_accent", "icon_info"),
        };

        IconBadge[!Border.BackgroundProperty] = new DynamicResourceExtension(bgKey);
        SemanticIcon[!PathIcon.ForegroundProperty] = new DynamicResourceExtension(fgKey);
        SemanticIcon[!PathIcon.DataProperty] = new DynamicResourceExtension(iconResourceKey ?? defaultIconKey);
    }

    private void OnDialogKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _onEscape is not null)
        {
            e.Handled = true;
            _onEscape();
        }
    }

    private void OnDialogLoaded(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_onLoaded is not null)
        {
            _onLoaded();
            return;
        }
        _buttons.FirstOrDefault(button => button.IsDefault)?.Focus();
    }
}
