using Xunit;

namespace FireAxe.Core.Tests;

public class WindowLayoutTests
{
    private static readonly WorkArea Primary = new(0, 40, 1920, 1040, 1);

    [Fact]
    public void TinyLegacyDimensionsRespectMinimumAndLeaveFrameInsideWorkArea()
    {
        var layout = WindowLayout.Restore(new(1919, 1079, -1, 0), Primary, 16, 39);
        Assert.Equal(WindowLayout.MinimumWidth, layout.Width);
        Assert.Equal(WindowLayout.MinimumHeight, layout.Height);
        Assert.Equal(1920, layout.X + layout.Width + 16);
        Assert.Equal(1080, layout.Y + layout.Height + 39);
    }

    [Fact]
    public void MissingOrInvalidDimensionsUseDefaultClientSize()
    {
        var layout = WindowLayout.Restore(new(null, null, double.NaN, double.PositiveInfinity), Primary, 16, 39);
        Assert.Equal(1145, layout.Width);
        Assert.Equal(700, layout.Height);
        Assert.Equal(layout, WindowLayout.Restore(default, Primary, 16, 39));
    }

    [Theory]
    [InlineData(-1920, 50)]
    [InlineData(2000, 300)]
    [InlineData(50, -1000)]
    [InlineData(int.MaxValue, int.MinValue)]
    public void DisconnectedOrOffscreenOriginRecentersOnFallbackDisplay(int x, int y)
    {
        var layout = WindowLayout.Restore(new(x, y, 900, 600), Primary, 16, 40);
        Assert.Equal(502, layout.X);
        Assert.Equal(240, layout.Y);
    }

    [Fact]
    public void ConnectedNegativeOriginDisplayKeepsLogicalSizeAtNewScale()
    {
        var area = new WorkArea(-2560, -400, 2560, 1400, 1.5);
        var layout = WindowLayout.Restore(new(-2300, -200, 960, 640), area, 16, 39);
        Assert.Equal((-2300, -200, 960d, 640d), (layout.X, layout.Y, layout.Width, layout.Height));
    }

    [Theory]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(1.75)]
    [InlineData(2)]
    public void OversizedClientAndFrameFitAtFractionalDpi(double scale)
    {
        var area = new WorkArea(1920, 0, 1901, 1039, scale);
        var layout = WindowLayout.Restore(new(3000, 900, 99999, 99999), area, 16, 39);
        Assert.InRange(layout.X + (layout.Width + 16) * scale, 3821 - scale, 3821);
        Assert.InRange(layout.Y + (layout.Height + 39) * scale, 1039 - scale, 1039);
        Assert.True(layout.X >= area.X && layout.Y >= area.Y);
    }

    [Fact]
    public void SmallDesktopLowersMinimumAndUsesCompactLayout()
    {
        var layout = WindowLayout.Restore(default, new(0, 0, 1280, 900, 2), 16, 39);
        Assert.Equal((624d, 411d), (layout.Width, layout.Height));
        Assert.Equal((layout.Width, layout.Height), (layout.MinWidth, layout.MinHeight));
        Assert.True(new ExplorerLayout(false, true).Resize(layout.Width - 24).Compact);
    }

    [Fact]
    public void MaximizedBoundsAndTransientZeroClientNeverReplaceNormalMemory()
    {
        var normal = new WindowBounds(120, 90, 860, 610);
        var maximized = new WindowBounds(-8, -8, 1920, 1040);
        Assert.Equal(normal, WindowLayout.Remember(default, normal, normal: true));
        Assert.Equal(normal, WindowLayout.Remember(normal, maximized, normal: false));
        Assert.Equal(normal, WindowLayout.Remember(normal, new(0, 0, 0, 0), normal: true));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TemporaryDetailsBelowListNeverChangesWidePreference(bool preferDetails)
    {
        var start = new ExplorerLayout(false, preferDetails);
        var narrow = start.Resize(ExplorerLayout.SplitWidth - 1);
        Assert.Equal(DetailsPlacement.Hidden, narrow.Placement);
        var open = narrow.Toggle().Resize(680);
        Assert.Equal(DetailsPlacement.Below, open.Placement);
        Assert.Equal(DetailsPlacement.Hidden, open.Toggle().Placement);
        Assert.Equal(start, open.Resize(ExplorerLayout.SplitWidth));
        Assert.Equal(DetailsPlacement.Hidden, open.Resize(1200).Resize(680).Placement);
    }

    [Fact]
    public void WideTogglePersistsAcrossAutoCollapseAndToolbarUsesActualListWidth()
    {
        var layout = new ExplorerLayout(false, true).Toggle().Resize(680).Resize(1100);
        Assert.Equal(DetailsPlacement.Hidden, layout.Placement);
        Assert.Equal(DetailsPlacement.Side, layout.Toggle().Placement);
        Assert.True(ExplorerLayout.UseMore(1100, ExplorerLayout.ToolbarWidth - 1));
        Assert.True(ExplorerLayout.UseMore(900, 900));
        Assert.False(ExplorerLayout.UseMore(1100, ExplorerLayout.ToolbarWidth));
    }
}
