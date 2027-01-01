extern alias Gui;
using Gui::FireAxe.ViewModels;
using Xunit;

namespace FireAxe.Core.Tests;

public class AppUpdateSessionTests
{
    private static readonly AppUpdateCheckResult Latest = new(AppUpdateCheckStatus.UpToDate);

    [Fact]
    public async Task FastManualCheckDoesNotFlashProgress()
    {
        var visible = new List<bool>();
        var session = new AppUpdateSession(visible.Add);
        var result = await session.CheckAsync(false, _ => Task.FromResult(Latest));
        Assert.False(result!.Value.Silent);
        Assert.Empty(visible);
    }

    [Fact]
    public async Task CompletionBeforeThresholdCancelsPendingProgress()
    {
        var visible = new List<bool>();
        CancellationToken pending = default;
        TimeSpan threshold = default;
        var session = new AppUpdateSession(visible.Add, (delay, token) =>
        {
            threshold = delay;
            pending = token;
            return Task.Delay(Timeout.Infinite, token);
        });
        var request = new TaskCompletionSource<AppUpdateCheckResult>();
        var check = session.CheckAsync(false, _ => request.Task);
        Assert.Equal(TimeSpan.FromMilliseconds(250), threshold);
        request.SetResult(Latest);
        await check;
        Assert.True(pending.IsCancellationRequested);
        Assert.Empty(visible);
    }

    [Fact]
    public async Task BackgroundCheckStaysSilent()
    {
        var visible = new List<bool>();
        var session = new AppUpdateSession(visible.Add, (_, _) => Task.CompletedTask);
        var request = new TaskCompletionSource<AppUpdateCheckResult>();
        var check = session.CheckAsync(true, _ => request.Task);
        request.SetResult(new(AppUpdateCheckStatus.Failed));
        Assert.True((await check)!.Value.Silent);
        Assert.Empty(visible);
    }

    [Fact]
    public async Task ManualClickAdoptsStartupCheckAndReportsOnlyOnce()
    {
        var visible = new List<bool>();
        var session = new AppUpdateSession(visible.Add, (_, _) => Task.CompletedTask);
        var request = new TaskCompletionSource<AppUpdateCheckResult>();
        var check = session.CheckAsync(true, _ => request.Task);
        Assert.Empty(visible);
        Assert.Null(await session.CheckAsync(false, _ => throw new Exception("Duplicate request")));
        Assert.Null(await session.CheckAsync(false, _ => throw new Exception("Duplicate request")));
        Assert.Equal([true], visible);
        request.SetResult(Latest);
        var result = await check;
        Assert.False(result!.Value.Silent);
        Assert.Same(Latest, result.Value.Result);
        Assert.Equal([true, false], visible);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CanceledCheckCannotHideRetryOrReportLateFeedback(bool lateFailure)
    {
        var visible = new List<bool>();
        var session = new AppUpdateSession(visible.Add, (_, _) => Task.CompletedTask);
        var old = new TaskCompletionSource<AppUpdateCheckResult>();
        var retry = new TaskCompletionSource<AppUpdateCheckResult>();
        CancellationToken original = default;
        var first = session.CheckAsync(false, token => { original = token; return old.Task; });
        session.Cancel();
        Assert.True(original.IsCancellationRequested);
        var second = session.CheckAsync(false, _ => retry.Task);
        if (lateFailure) old.SetException(new IOException());
        else old.SetResult(new(AppUpdateCheckStatus.UpdateAvailable, "v9.0.0"));
        Assert.Null(await first);
        Assert.Equal([true, false, true], visible);
        retry.SetResult(Latest);
        Assert.Same(Latest, (await second)!.Value.Result);
        Assert.Equal([true, false, true, false], visible);
    }
}
