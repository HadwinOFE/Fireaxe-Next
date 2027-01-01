extern alias Gui;
using Gui::FireAxe.Views;
using Xunit;

namespace FireAxe.Core.Tests;

public class ResultNoticeQueueTests
{
    [Fact]
    public void PersistentUpdateSurvivesTimeoutAndChangesInPlace()
    {
        var queue = new ResultNoticeQueue();
        var update = queue.AddUpdate("View", () => { });
        update.Progress = .42;
        queue.Advance(0, 3, true, false);
        queue.Advance(60000, 3, true, false);
        Assert.Same(update, queue[0]);
        Assert.False(update.CanDismiss);
        Assert.False(queue.NeedsFrame);
        Assert.Equal(.42, update.Progress);
        update.Progress = 1;
        update.Install = () => Task.CompletedTask;
        queue.Advance(60000, 3, true, false);
        Assert.NotNull(queue[0].Install);
        Assert.True(queue.Remove(update));
        Assert.Equal(0, queue.Count);
    }

    private static ResultNoticeQueue Burst(int slots = 3, bool motion = true)
    {
        var queue = new ResultNoticeQueue();
        foreach (var text in new[] { "A", "B", "C", "D" }) queue.Enqueue(text);
        queue.Advance(0, slots, true, motion);
        return queue;
    }

    [Fact]
    public void DeletionUndoAndRecursiveUndoRemainIndependent()
    {
        var queue = new ResultNoticeQueue();
        int undo = 0, committed = 0;
        var first = queue.AddDeletion("first", () => undo++, () => committed++);
        var second = queue.AddDeletion("second", () => undo++, () => committed++);
        queue.Advance(0, 1, true, false);
        queue.Undo(second);
        Assert.Equal(0, undo);
        queue.SetRecursive("recursive", () => undo++);
        queue.Advance(0, 1, true, false);
        queue.Advance(5000, 1, true, false);
        queue.Undo(queue[0]);
        queue.Advance(0, 1, true, false);
        Assert.Equal(8000, first.Remaining);
        queue.Undo(first);
        queue.Undo(first);
        queue.Advance(0, 1, true, false);
        Assert.Equal(2, undo);
        Assert.Equal(0, committed);
        second.Dismiss();
        second.Dismiss();
        queue.Advance(0, 1, true, false);
        Assert.Equal(1, committed);
        Assert.Equal(0, queue.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AllPausedStopsFrameRequestsAndExpiryCommitsExactlyOnce(bool motion)
    {
        var queue = new ResultNoticeQueue();
        int committed = 0;
        var entry = queue.AddDeletion("delete", () => Assert.Fail("expired"), () => committed++);
        queue.Advance(0, 1, true, motion);
        entry.Paused = true;
        queue.Advance(20000, 1, true, motion);
        Assert.False(queue.NeedsFrame);
        Assert.Equal(0, committed);
        entry.Paused = false;
        Assert.True(queue.NeedsFrame);
        queue.Advance(8000, 1, true, motion);
        Assert.Equal(motion, queue.NeedsFrame);
        queue.Undo(entry);
        queue.Advance(150, 1, true, motion);
        Assert.Equal(1, committed);
        Assert.False(queue.NeedsFrame);
    }

    [Fact]
    public void DuplicateInfoRefreshesWithoutMergingDistinctReports()
    {
        var queue = new ResultNoticeQueue();
        queue.Enqueue("none", NoticeKind.Info);
        queue.Advance(0, 3, true, true);
        queue.Advance(3000, 3, true, true);
        for (int i = 0; i < 1000; i++) queue.Enqueue("none", NoticeKind.Info);
        Assert.Equal(1, queue.Count);
        Assert.Equal(5000, queue[0].Remaining);
        int clicked = 0;
        queue.Enqueue("exported", actionLabel: "folder", open: () => clicked++);
        queue.Enqueue("exported", actionLabel: "folder", open: () => clicked += 10);
        Assert.Equal(3, queue.Count);
        queue[1].Open!();
        queue[2].Open!();
        Assert.Equal(11, clicked);
        queue[1].Dismiss();
        Assert.Null(queue[1].Open);
    }

    [Fact]
    public void BurstWithRepeatedLayoutAndMotionChangesSettlesEveryDeletionExactlyOnce()
    {
        var queue = new ResultNoticeQueue();
        int pending = 0, settled = 0;
        var random = new Random(20261215);
        for (int step = 0; step < 10000; step++)
        {
            switch (random.Next(10))
            {
                case 0:
                    pending++;
                    queue.AddDeletion("delete", () => settled++, () => settled++);
                    break;
                case 1: queue.SetRecursive("enable", () => { }); break;
                case 2: queue.Enqueue("none", NoticeKind.Info); break;
                case 3: queue.SetOperation(NoticeOperation.Update, "check"); break;
                case 4: queue.ClearRecursive(); break;
                case 5 when queue.Shown > 0: queue[0].Dismiss(); break;
                case 6 when queue.Shown > 0: queue.Undo(queue[0]); break;
            }
            int slots = random.Next(1, 4);
            queue.Advance(random.Next(2000), slots, step % 4 != 0, step % 5 != 0);
            Assert.InRange(queue.Shown, 0, Math.Min(Math.Max(slots, 1), queue.Count));
        }
        while (queue.Count != 0) queue.Advance(9000, 3, true, false);
        Assert.True(pending > 900);
        Assert.Equal(pending, settled);
        Assert.False(queue.NeedsFrame);
    }

    [Fact]
    public void FourthWaitsForExitAndReflowWithoutLosingTime()
    {
        var queue = Burst();
        Assert.Equal(3, queue.Shown);
        Assert.True(queue.IsShown(queue[0]));
        queue.Advance(1000, 3, true, true);
        queue[1].Dismiss();
        queue.Advance(149, 3, true, true);
        Assert.True(queue[1].Closing);
        Assert.Equal(4, queue.Count);
        queue.Advance(1, 3, true, true);
        Assert.Equal(2, queue.Shown);
        queue.Advance(199, 3, true, true);
        Assert.False(queue.IsShown(queue[2]));
        queue.Advance(1, 3, true, true);
        Assert.Equal(3, queue.Shown);
        Assert.Equal("A", queue[0].Text);
        Assert.Equal("C", queue[1].Text);
        Assert.Equal("D", queue[2].Text);
        Assert.Equal(ResultNoticeQueue.Lifetime, queue[2].Remaining);
    }

    [Fact]
    public void HoverOrFocusPausesOneCardAndDeactivationPausesAll()
    {
        var queue = Burst();
        queue[0].Paused = true;
        queue.Advance(2000, 3, true, true);
        queue.Advance(60000, 3, false, true);
        Assert.Equal(5000, queue[0].Remaining);
        Assert.Equal(3000, queue[1].Remaining);
        queue[0].Paused = false;
        queue.Advance(1000, 3, true, true);
        Assert.Equal(4000, queue[0].Remaining);
        Assert.Equal(2000, queue[1].Remaining);
    }

    [Fact]
    public void SmallLayerShowsOneCardAndKeepsDisplacedEntries()
    {
        var queue = Burst();
        queue.Advance(1000, 3, true, true);
        queue.Advance(0, 1, true, false);
        Assert.Equal(1, queue.Shown);
        queue.Advance(4000, 1, true, false);
        Assert.Equal("B", queue[0].Text);
        Assert.Equal(4000, queue[0].Remaining);
        queue.Advance(500, 3, true, true);
        Assert.Equal(3, queue.Shown);
        Assert.Equal(3500, queue[0].Remaining);
        Assert.Equal(4000, queue[1].Remaining);
        Assert.Equal(5000, queue[2].Remaining);
    }

    [Fact]
    public void MotionOffSkipsTransitionsWithoutChangingLifetime()
    {
        var queue = Burst(motion: false);
        Assert.Equal(3, queue.Shown);
        queue.Advance(4999, 3, true, false);
        Assert.Equal(1, queue[0].Remaining);
        queue.Advance(1, 3, true, false);
        Assert.Equal(1, queue.Count);
        Assert.Equal("D", queue[0].Text);
        Assert.Equal(5000, queue[0].Remaining);
        Assert.True(queue.IsShown(queue[0]));
        queue.Advance(5000, 3, true, false);
        Assert.Equal(0, queue.Shown);
    }

    [Fact]
    public void TurningMotionOffDuringExitPromotesNextImmediately()
    {
        var queue = Burst();
        queue.Advance(200, 3, true, true);
        queue[0].Dismiss();
        queue.Advance(40, 3, true, true);
        queue.Advance(0, 3, true, false);
        Assert.Equal(3, queue.Shown);
        Assert.Equal("B", queue[0].Text);
        Assert.Equal("D", queue[2].Text);
        Assert.Equal(5000, queue[2].Remaining);
    }

    [Fact]
    public void ShrinkingDuringReflowNeverLeavesACardAboveTheClearArea()
    {
        var queue = Burst();
        queue.Advance(300, 3, true, true);
        queue[0].Dismiss();
        queue.Advance(150, 3, true, true);
        Assert.Equal(2, queue.Shown);
        queue.Advance(0, 2, true, true);
        Assert.Equal(2, queue.Shown);
        Assert.Equal("B", queue[0].Text);
        Assert.Equal("C", queue[1].Text);
        Assert.False(queue.IsShown(queue[2]));
    }

    [Fact]
    public void ExportDetailsDoNotImplyWarningOrInheritUpdateActions()
    {
        var queue = new ResultNoticeQueue();
        string path = new string('a', 180) + ".addonroot";
        queue.Enqueue("exported", details: path);
        queue.SetOperation(NoticeOperation.Update, "failed", "HTTP 503", () => Assert.Fail("Stale retry"));
        queue.Enqueue("export failed", NoticeKind.Warning, "access denied");
        queue.Advance(0, 3, true, false);
        Assert.Equal(NoticeKind.Success, queue[0].Kind);
        Assert.Equal(path, queue[0].Details);
        Assert.Equal(NoticeKind.Warning, queue[1].Kind);
        Assert.True(queue.ClearOperation(NoticeOperation.Update));
        queue.Advance(0, 1, true, false);
        Assert.Equal(path, queue[0].Details);
        queue.Advance(ResultNoticeQueue.Lifetime, 1, true, false);
        Assert.Equal(NoticeKind.Warning, queue[0].Kind);
        Assert.Equal("access denied", queue[0].Details);
        Assert.Null(queue[0].Retry);
    }

    [Fact]
    public void EmptyResultWaitsBehindUndoAndKeepsItsKindWhenPromoted()
    {
        var queue = new ResultNoticeQueue();
        queue.SetRecursive("enabled", () => { });
        queue.Enqueue("no redundant files", NoticeKind.Info);
        queue.Enqueue("deleted");
        queue.Advance(0, 1, true, false);
        queue.Advance(ResultNoticeQueue.UndoLifetime, 1, true, false);
        Assert.Equal(NoticeKind.Info, queue[0].Kind);
        Assert.Equal(ResultNoticeQueue.Lifetime, queue[0].Remaining);
        Assert.Null(queue[0].Details);
        queue.Advance(0, 3, true, false);
        Assert.Equal(NoticeKind.Info, queue[0].Kind);
        Assert.Equal(NoticeKind.Success, queue[1].Kind);
    }

    [Fact]
    public void NewCheckClearsQueuedFailureWithoutDiscardingOtherResults()
    {
        var queue = Burst(1);
        queue.SetOperation(NoticeOperation.Update, "failed", "HTTP 503", () => Assert.Fail("Stale retry"));
        Assert.True(queue.ClearOperation(NoticeOperation.Update));
        Assert.Equal(4, queue.Count);
        Assert.Equal(1, queue.Shown);
        Assert.Equal("A", queue[0].Text);
        Assert.False(queue.ClearOperation(NoticeOperation.Update));
    }

    [Fact]
    public void UpdateFailureSurvivesLayerResizeAndExpiresWithNoRetry()
    {
        var queue = new ResultNoticeQueue();
        queue.SetOperation(NoticeOperation.Update, "failed", "HTTP 500", () => { });
        queue.Advance(0, 3, true, true);
        var failure = queue[0];
        queue.Advance(1000, 1, true, false);
        Assert.Equal("HTTP 500", failure.Details);
        Assert.NotNull(failure.Retry);
        queue.Advance(4000, 1, true, false);
        Assert.Equal(0, queue.Count);
        Assert.True(failure.Closing);
        Assert.False(queue.ClearOperation(NoticeOperation.Update));
    }

    [Fact]
    public void RetryCanOnlyBeTakenOnceEvenDuringAnimatedExit()
    {
        var queue = new ResultNoticeQueue();
        int calls = 0;
        queue.SetOperation(NoticeOperation.Import, "import", "invalid", () => calls++);
        queue.Advance(0, 3, true, true);
        var entry = queue[0];
        queue.TakeRetry(entry)?.Invoke();
        Assert.True(entry.Closing);
        Assert.Null(entry.Retry);
        Assert.Null(queue.TakeRetry(entry));
        queue.Advance(150, 3, true, true);
        Assert.Equal(1, calls);
        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public void QueuedRetryCannotRunAndNewFailureSupersedesIt()
    {
        var queue = new ResultNoticeQueue();
        queue.Enqueue("other");
        queue.SetOperation(NoticeOperation.ScanAll, "scan", "old", () => Assert.Fail("Old scan"));
        queue.Advance(0, 1, true, false);
        var old = queue[1];
        Assert.Null(queue.TakeRetry(old));
        Assert.NotNull(old.Retry);
        queue.SetOperation(NoticeOperation.ScanAll, "scan", "new", () => { });
        Assert.Null(old.Retry);
        Assert.Equal(2, queue.Count);
        Assert.Equal("other", queue[0].Text);
        queue.Advance(ResultNoticeQueue.Lifetime, 1, true, false);
        Assert.Equal("new", queue[0].Details);
        Assert.NotNull(queue.TakeRetry(queue[0]));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void TargetChangeKeepsDetailsButReleasesRetryWithoutAffectingUpdates(int slots)
    {
        var queue = new ResultNoticeQueue();
        queue.SetOperation(NoticeOperation.Update, "update", "timeout", () => { });
        queue.SetOperation(NoticeOperation.Export, "export", "locked", () => Assert.Fail("Selection changed"));
        queue.Advance(0, slots, true, false);
        Assert.True(queue.DisableRetry(NoticeOperation.Export));
        Assert.False(queue.DisableRetry(NoticeOperation.Export));
        Assert.NotNull(queue.TakeRetry(queue[0]));
        queue.Advance(0, 3, true, false);
        Assert.Equal("locked", queue[0].Details);
        Assert.Null(queue[0].Retry);
        Assert.Null(queue.TakeRetry(queue[0]));
        Assert.False(queue[0].Closing);
    }

    [Fact]
    public void DismissAndExpiryReleaseCallbacksBeforeSlotReuse()
    {
        var queue = new ResultNoticeQueue();
        queue.SetOperation(NoticeOperation.ScanSelection, "scan", "failed", () => Assert.Fail("Expired"));
        queue.SetOperation(NoticeOperation.Convert, "convert", "busy", () => Assert.Fail("Dismissed"));
        queue.Advance(0, 3, true, true);
        queue[1].Dismiss();
        Assert.Null(queue[1].Retry);
        queue.Advance(ResultNoticeQueue.Lifetime, 3, true, true);
        Assert.Null(queue[0].Retry);
        Assert.Null(queue.TakeRetry(queue[0]));
    }

    [Fact]
    public void TimedExitStartsAtZeroRemaining()
    {
        var queue = Burst();
        queue.Advance(180, 3, true, true);
        queue.Advance(4820, 3, true, true);
        Assert.True(queue[0].Closing);
        Assert.Equal(0, queue[0].Remaining);
        queue.Advance(150, 3, true, true);
        Assert.Equal("D", queue[0].Text);
        Assert.Equal(5000, queue[0].Remaining);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(1)]
    [InlineData(3)]
    public void RecursiveNoticeTakesPriorityWithoutConsumingDisplacedTime(int slots)
    {
        var queue = Burst(slots);
        queue.Advance(800, slots, true, true);
        var displaced = queue[queue.Shown - 1];
        queue.SetRecursive("Enabled", () => { });
        queue.Advance(0, slots, true, true);
        Assert.Equal(Math.Max(1, slots), queue.Shown);
        Assert.Equal("Enabled", queue[0].Text);
        Assert.False(queue.IsShown(displaced));
        queue.Advance(2000, slots, true, true);
        Assert.Equal(6000, queue[0].Remaining);
        Assert.Equal(4200, displaced.Remaining);
        queue.ClearRecursive();
        queue.Advance(0, slots, true, true);
        Assert.True(queue.IsShown(displaced));
        Assert.Equal("A", queue[0].Text);
    }

    [Fact]
    public void OnlyLatestChangeIsUndoableAndOnlyOnce()
    {
        var queue = new ResultNoticeQueue();
        int count = 0;
        queue.SetRecursive("Enabled", () => count += 10);
        var old = queue[0];
        queue.SetRecursive("Disabled", () =>
        {
            count++;
            queue.SetRecursive("Restored", null);
        });
        var current = queue[0];
        queue.SetRecursive("No changes", null, unchanged: true);
        Assert.Same(current, queue[0]);
        queue.Undo(old);
        queue.Undo(current);
        queue.Undo(current);
        Assert.Equal(1, count);
        Assert.Null(old.Undo);
        Assert.Null(current.Undo);
        Assert.Equal("Restored", queue[0].Text);
        Assert.Equal(4000, queue[0].Remaining);
    }

    [Fact]
    public void ExpiryOrLibrarySwitchReleasesUndo()
    {
        var queue = new ResultNoticeQueue();
        queue.SetRecursive("Enabled", () => Assert.Fail("Already expired"));
        var old = queue[0];
        old.Paused = true;
        queue.Advance(9000, 3, true, true);
        Assert.Equal(8000, old.Remaining);
        old.Paused = false;
        queue.Advance(8000, 3, true, true);
        Assert.True(old.Closing);
        queue.Undo(old);
        queue.SetRecursive("Disabled", () => Assert.Fail("Wrong library"));
        var newer = queue[0];
        queue.ClearRecursive();
        queue.Undo(newer);
        Assert.Null(newer.Undo);
        Assert.Equal(0, queue.Count);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(201, 1)]
    [InlineData(202, 2)]
    [InlineData(292, 3)]
    [InlineData(1000, 3)]
    public void CardsStackDownFromTopRightWithinLayer(int height, int expected)
    {
        Assert.Equal(16, ResultNoticeQueue.Inset);
        Assert.Equal(expected, ResultNoticeQueue.Slots(height));
        Assert.Equal(0, ResultNoticeQueue.RowOffset(0));
        Assert.Equal(90, ResultNoticeQueue.RowOffset(1));
        Assert.Equal(180, ResultNoticeQueue.RowOffset(2));
    }
}
