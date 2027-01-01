using AwAUI.Headless;
using AwAUI.UI;
using FireAxe.AwAUIApp.Platform;
using Xunit;

namespace FireAxe.AwAUIApp.Tests;

public sealed class NoticeTests
{
    private readonly HeadlessPlatform _backend = new() { FrameInterval = TimeSpan.FromSeconds(1) };
    private NoticeService CreateService() => new(UIClock.FromPlatform(_backend.Clock));

    private void AdvanceSeconds(int seconds)
    {
        for (int i = 0; i < seconds; i++) _backend.RunFrame();
    }

    [Fact]
    public void AutoPushRefreshesOneSuccessCardWithoutResettingTheWarning()
    {
        using var notices = CreateService();
        var warning = notices.ShowAction("failed", "reason", () => { }, false);
        notices.ShowAutoPushSuccess("+1 -0", false);
        var first = notices.Active[1];
        AdvanceSeconds(2);
        notices.ShowAutoPushSuccess("+0 -2", false);
        Assert.Equal(2, notices.Active.Count);
        Assert.Same(warning, notices.Active[0]);
        Assert.Equal("reason", warning.ActionLabel);
        Assert.Equal(TimeSpan.FromSeconds(6), warning.Remaining);
        Assert.Same(first, notices.Active[1]);
        Assert.Equal("+0 -2", first.Text);
        Assert.Equal(TimeSpan.FromSeconds(5), first.Remaining);
        first.SetHovered(true);
        notices.ShowAutoPushSuccess("+2 -2", false);
        AdvanceSeconds(8);
        Assert.Same(first, Assert.Single(notices.Active));
        first.SetHovered(false);
        AdvanceSeconds(5);
        Assert.Empty(notices.Active);
    }

    [Fact]
    public void ThreeVisibleSlotsDoNotChargeTimeToQueuedNotices()
    {
        using var notices = CreateService();
        foreach (var item in new[] { "a", "b", "c", "d" }) notices.Show(item);
        Assert.Equal(["a", "b", "c"], notices.Active.Select(n => n.Text));
        AdvanceSeconds(4);
        Assert.All(notices.Active, n => Assert.Equal(TimeSpan.FromSeconds(1), n.Remaining));
        AdvanceSeconds(1);
        var next = Assert.Single(notices.Active);
        Assert.Equal("d", next.Text);
        Assert.Equal(TimeSpan.FromSeconds(5), next.Remaining);
        AdvanceSeconds(5);
        Assert.Empty(notices.Active);
    }

    [Fact]
    public void CountdownResumesOnlyAfterHoverAndFocusBothLeave()
    {
        using var notices = CreateService();
        notices.Show("pause");
        var item = Assert.Single(notices.Active);
        AdvanceSeconds(2);
        item.SetHovered(true);
        item.SetFocused(true);
        AdvanceSeconds(9);
        item.SetHovered(false);
        AdvanceSeconds(3);
        Assert.True(item.Paused);
        Assert.Equal(TimeSpan.FromSeconds(3), item.Remaining);
        item.SetFocused(false);
        AdvanceSeconds(2);
        Assert.Equal(TimeSpan.FromSeconds(1), item.Remaining);
        AdvanceSeconds(1);
        Assert.Empty(notices.Active);
    }

    [Fact]
    public void UndoRunsOnceAndNeverAfterExpiryOrDismissal()
    {
        using var notices = CreateService();
        int undone = 0;
        notices.Show("first", () => undone++);
        var first = Assert.Single(notices.Active);
        first.Undo();
        first.Undo();
        Assert.Equal(1, undone);
        Assert.Empty(notices.Active);

        notices.Show("second", () => undone++);
        var second = Assert.Single(notices.Active);
        AdvanceSeconds(8);
        second.Undo();
        Assert.False(second.CanUndo);
        Assert.Equal(1, undone);
        Assert.Empty(notices.Active);

        notices.Show("third", () => undone++, statusBarFallback: true);
        var third = Assert.Single(notices.Active);
        Assert.True(third.StatusBarFallback);
        third.Dismiss();
        third.Undo();
        Assert.Equal(1, undone);
    }

    [Fact]
    public void DisposalCancelsTimersAndPendingActions()
    {
        using var notices = CreateService();
        notices.Show("pending", () => Assert.Fail("Undo called after disposal"));
        var item = Assert.Single(notices.Active);
        notices.Dispose();
        AdvanceSeconds(10);
        item.Undo();
        Assert.Empty(notices.Active);
    }
}
