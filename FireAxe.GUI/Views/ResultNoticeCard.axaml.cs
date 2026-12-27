using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using FireAxe.Resources;
using System;

namespace FireAxe.Views;

public partial class ResultNoticeCard : UserControl
{
    private readonly ScaleTransform _bar = new();
    private int _row = -1;
    private bool _exiting;

    public ResultNoticeCard()
    {
        InitializeComponent();
        Width = ResultNoticeQueue.Width;
        Height = ResultNoticeQueue.Height;
        remaining.RenderTransform = _bar;
        Canvas.SetRight(this, ResultNoticeQueue.Inset);
        Canvas.SetTop(this, ResultNoticeQueue.Inset);
    }

    internal ResultNoticeCard(ResultNoticeQueue.Entry entry, ResultNoticeHost host) : this()
    {
        dismiss.IsVisible = entry.CanDismiss;
        install.Click += async (_, _) =>
        {
            if (entry.Install is { } apply) await apply();
        };
        UpdateMessage(entry);
        if (entry.Kind == NoticeKind.Warning)
            AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Assertive);
        if (entry.Commit != null) ToolTip.SetTip(message, entry.Text);
        if (entry.Operation == NoticeOperation.AutoPushWarning) ToolTip.SetTip(message, entry.Details);
        undo.IsVisible = entry.Undo != null;
        undo.Click += (_, _) => host.Undo(entry);
        SetDetailsButton(details, entry);
        ApplyKind(cardContent, entry.Kind);
        retry.Click += (_, _) => host.Retry(entry);
        details.Click += (_, _) => host.ShowDetails(entry);
        dismiss.Click += (_, _) => host.Dismiss(entry);
        UpdateTime(entry);
    }

    internal void SetRetryVisible(bool visible) => retry.IsVisible = visible;

    private static void SetDetailsButton(Button button, ResultNoticeQueue.Entry entry)
    {
        button.Content = entry.ActionLabel ?? Texts.Details;
        button.IsVisible = entry.Details != null || entry.Open != null;
    }

    private static void ApplyKind(Grid content, NoticeKind kind)
    {
        content.Classes.Set("warning", kind == NoticeKind.Warning);
        content.Classes.Set("info", kind == NoticeKind.Info);
    }

    // Only change transform targets on entry, reflow and exit. Avalonia handles
    // interpolation with the same easing as the original recursive notice.
    internal void Place(int row, bool closing, bool snap, TimeSpan enter, TimeSpan exit)
    {
        if (_row == row && closing == _exiting && !snap) return;
        int y = ResultNoticeQueue.RowOffset(row);
        bool animate = Motion.IsEnabled && (!snap || _row < 0);
        if (_row < 0 && animate)
        {
            Opacity = 0;
            RenderTransform = TransformOperations.Parse($"translate(20px, {y}px)");
        }
        if (!animate)
            Transitions = null;
        else if (closing)
            Transitions = DialogAnimation.CreateTransitions(exit, new CubicEaseIn());
        else if (_row < 0 || Transitions == null)
            Transitions = DialogAnimation.CreateTransitions(enter, new CubicEaseOut());

        _row = row;
        _exiting = closing;
        IsHitTestVisible = !closing;
        IsEnabled = !closing;
        Opacity = closing ? 0 : 1;
        RenderTransform = TransformOperations.Parse($"translate({(closing ? 20 : 0)}px, {y}px)");
    }

    internal void UpdateMessage(ResultNoticeQueue.Entry entry)
    {
        message.Text = entry.Text;
        if (entry.Operation == NoticeOperation.AutoPush) ToolTip.SetTip(message, entry.Text);
        AutomationProperties.SetName(this, entry.Operation == NoticeOperation.AutoPushWarning ? entry.Details : entry.Text);
    }

    internal void UpdateDownload(ResultNoticeQueue.Entry entry)
    {
        UpdateMessage(entry);
        ApplyKind(cardContent, entry.Kind);
        bool ready = entry.Install != null;
        install.IsVisible = ready;
        Grid.SetColumnSpan(message, ready ? 2 : 1);
        Grid.SetRow(actions, ready ? 1 : 0);
        Grid.SetColumn(actions, ready ? 1 : 2);
        actions.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
        UpdateTime(entry);
    }

    internal void UpdateTime(ResultNoticeQueue.Entry entry)
    {
        _bar.ScaleX = entry.Progress ?? entry.Remaining / entry.Duration;
    }
}
