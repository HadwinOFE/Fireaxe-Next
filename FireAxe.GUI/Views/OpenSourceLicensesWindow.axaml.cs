using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using FireAxe.Resources;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace FireAxe.Views;

public partial class OpenSourceLicensesWindow : Window
{
    private static readonly IBrush TextPrimary = Brush.Parse("#FFE6EDF3");
    private static readonly IBrush TextBody = Brush.Parse("#FFD0D7DE");
    private static readonly IBrush TextHeading = Brush.Parse("#FFFFFFFF");
    private static readonly IBrush TextMuted = Brush.Parse("#FF9DA7B3");
    private static readonly IBrush LinkBrush = Brush.Parse("#FF6CB6FF");
    private static readonly IBrush DividerBrush = Brush.Parse("#FF262B33");
    private static readonly IBrush CodeBg = Brush.Parse("#FF161B22");
    private static readonly IBrush CodeBorder = Brush.Parse("#FF30363D");
    private static readonly FontFamily MonoFont = new("Consolas, Cascadia Mono, Courier New, monospace");
    private static readonly Regex MarkdownLinkRegex = new(@"\[([^\]]+)\]\(([^)]+)\)", RegexOptions.Compiled);

    private string _currentRawText = "";

    public OpenSourceLicensesWindow()
    {
        InitializeComponent();
        Components.SelectionChanged += (_, _) => RenderSelected();
        Components.SelectedIndex = 0;
    }

    private void RenderSelected()
    {
        CopyStatus.Text = "";
        DocumentHost.Children.Clear();
        DocumentScroller.Offset = Vector.Zero;

        switch (Components.SelectedIndex)
        {
            case 0:
                _currentRawText = Read("Apache-2.0.txt");
                RenderPlainText(_currentRawText);
                break;
            case 1:
                string relink = Read("LGPL-RELINKING.md");
                string notice = Read("NOTICE.txt");
                _currentRawText = relink + Environment.NewLine + Environment.NewLine + notice;
                RenderMarkdown(relink);
                DocumentHost.Children.Add(new Border
                {
                    Height = 1,
                    Background = DividerBrush,
                    Margin = new Thickness(0, 12, 0, 6)
                });
                RenderPlainText(notice);
                break;
            case 2:
                _currentRawText = Read("LGPL-2.1.txt");
                RenderPlainText(_currentRawText);
                break;
            default:
                _currentRawText = Read("NOTICE.txt");
                RenderPlainText(_currentRawText);
                break;
        }
    }

    private void RenderPlainText(string text)
    {
        string normalized = text.Replace("\r\n", "\n");
        var block = new StringBuilder();
        void Flush()
        {
            if (block.Length == 0) return;
            DocumentHost.Children.Add(new SelectableTextBlock
            {
                Text = block.ToString().TrimEnd('\n'),
                FontFamily = MonoFont,
                FontSize = 12.5,
                LineHeight = 20,
                Foreground = TextPrimary,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 4)
            });
            block.Clear();
        }

        int linesInBlock = 0;
        foreach (string line in normalized.Split('\n'))
        {
            if (line.Length == 0 && linesInBlock >= 24)
            {
                Flush();
                linesInBlock = 0;
                continue;
            }
            block.Append(line).Append('\n');
            linesInBlock++;
        }
        Flush();
    }

    private void RenderMarkdown(string markdown)
    {
        string[] lines = markdown.Replace("\r\n", "\n").Split('\n');
        var paragraph = new List<string>();
        bool inCode = false;
        var code = new StringBuilder();

        void FlushParagraph()
        {
            if (paragraph.Count == 0) return;
            string text = string.Join(" ", paragraph).Trim();
            paragraph.Clear();
            if (text.Length == 0) return;

            if (MarkdownLinkRegex.IsMatch(text))
            {
                AddRichLine(text);
                return;
            }

            DocumentHost.Children.Add(new SelectableTextBlock
            {
                Text = text,
                FontSize = 13.5,
                LineHeight = 22,
                Foreground = TextBody,
                TextWrapping = TextWrapping.Wrap
            });
        }

        void FlushCode()
        {
            string codeText = code.ToString().TrimEnd('\n');
            code.Clear();
            var content = new SelectableTextBlock
            {
                Text = codeText,
                FontFamily = MonoFont,
                FontSize = 12.5,
                LineHeight = 20,
                Foreground = TextPrimary,
                TextWrapping = TextWrapping.NoWrap
            };
            DocumentHost.Children.Add(new Border
            {
                Background = CodeBg,
                BorderBrush = CodeBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 10),
                Margin = new Thickness(0, 2, 0, 4),
                Child = new ScrollViewer
                {
                    HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                    VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                    Content = content
                }
            });
        }

        foreach (string rawLine in lines)
        {
            string trimmed = rawLine.Trim();
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                if (inCode)
                {
                    FlushCode();
                    inCode = false;
                }
                else
                {
                    FlushParagraph();
                    inCode = true;
                }
                continue;
            }

            if (inCode)
            {
                code.Append(rawLine).Append('\n');
                continue;
            }

            if (trimmed.Length == 0)
            {
                FlushParagraph();
                continue;
            }

            if (trimmed.StartsWith("### ", StringComparison.Ordinal))
            {
                FlushParagraph();
                DocumentHost.Children.Add(new SelectableTextBlock
                {
                    Text = trimmed[4..].Trim(),
                    FontSize = 14.5,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = TextHeading,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 6, 0, 0)
                });
                continue;
            }

            if (trimmed.StartsWith("## ", StringComparison.Ordinal))
            {
                FlushParagraph();
                DocumentHost.Children.Add(new SelectableTextBlock
                {
                    Text = trimmed[3..].Trim(),
                    FontSize = 16,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = TextHeading,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 10, 0, 2)
                });
                continue;
            }

            if (trimmed.StartsWith("# ", StringComparison.Ordinal))
            {
                FlushParagraph();
                DocumentHost.Children.Add(new SelectableTextBlock
                {
                    Text = trimmed[2..].Trim(),
                    FontSize = 20,
                    FontWeight = FontWeight.Bold,
                    Foreground = TextHeading,
                    TextWrapping = TextWrapping.Wrap
                });
                DocumentHost.Children.Add(new Border
                {
                    Height = 1,
                    Background = DividerBrush,
                    Margin = new Thickness(0, 2, 0, 4)
                });
                continue;
            }

            if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal))
            {
                FlushParagraph();
                DocumentHost.Children.Add(new SelectableTextBlock
                {
                    Text = "• " + trimmed[2..].Trim(),
                    FontSize = 13.5,
                    LineHeight = 22,
                    Foreground = TextBody,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(12, 0, 0, 0)
                });
                continue;
            }

            paragraph.Add(trimmed);
        }

        if (inCode) FlushCode();
        FlushParagraph();
    }

    private void AddRichLine(string line)
    {
        var panel = new WrapPanel
        {
            ItemSpacing = 6,
            LineSpacing = 4,
            Margin = new Thickness(0, 2, 0, 2)
        };
        int cursor = 0;
        foreach (Match match in MarkdownLinkRegex.Matches(line))
        {
            if (match.Index > cursor)
            {
                string before = line[cursor..match.Index].Trim();
                if (before.Length > 0)
                {
                    panel.Children.Add(new SelectableTextBlock
                    {
                        Text = before,
                        FontSize = 13,
                        Foreground = TextMuted,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }
            }

            string label = match.Groups[1].Value;
            string target = match.Groups[2].Value.Trim();
            if (Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http")
            {
                panel.Children.Add(new HyperlinkButton
                {
                    Content = label,
                    NavigateUri = uri,
                    Padding = new Thickness(0),
                    Foreground = LinkBrush,
                    FontSize = 13,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            else if (target.Contains("LGPL-2.1", StringComparison.OrdinalIgnoreCase))
            {
                var btn = new HyperlinkButton
                {
                    Content = label,
                    Padding = new Thickness(0),
                    Foreground = LinkBrush,
                    FontSize = 13,
                    VerticalAlignment = VerticalAlignment.Center
                };
                btn.Click += (_, _) => Components.SelectedIndex = 2;
                panel.Children.Add(btn);
            }
            else if (target.Contains("NOTICE", StringComparison.OrdinalIgnoreCase))
            {
                var btn = new HyperlinkButton
                {
                    Content = label,
                    Padding = new Thickness(0),
                    Foreground = LinkBrush,
                    FontSize = 13,
                    VerticalAlignment = VerticalAlignment.Center
                };
                btn.Click += (_, _) => Components.SelectedIndex = 3;
                panel.Children.Add(btn);
            }
            else
            {
                panel.Children.Add(new SelectableTextBlock
                {
                    Text = label,
                    FontSize = 13,
                    Foreground = TextBody,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }

            cursor = match.Index + match.Length;
        }
        if (cursor < line.Length)
        {
            string after = line[cursor..].Trim();
            if (after.Length > 0)
            {
                panel.Children.Add(new SelectableTextBlock
                {
                    Text = after,
                    FontSize = 13,
                    Foreground = TextMuted,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
        }
        DocumentHost.Children.Add(panel);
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
            await clipboard.SetTextAsync(_currentRawText);
            CopyStatus.Text = Texts.LicenseCopied;
        }
        catch (Exception) { CopyStatus.Text = Texts.LicenseCopyFailed; }
    }
}
