extern alias Gui;
using Gui::FireAxe;
using System.Text.RegularExpressions;
using Xunit;

namespace FireAxe.Core.Tests;

public class WindowLayoutTests
{
    [Fact]
    public void DialogsAreFixedOrHaveUsableMinimumDimensions()
    {
        var gui = Path.GetFullPath("../../../../FireAxe.GUI", AppContext.BaseDirectory);
        var declarations = new Regex(@"\b(?:new\s+AppWindowSpec|(?:OpenOrActivate|ShowDialogAsync<[^()\s]+>)\s*\(\s*new)\s*\(");
        var conditional = new Regex(@"\b\w+\s*\?\s*(-?\d+)\s*:\s*(-?\d+)\b");
        var sizes = new Regex(@",\s*(-?\d+)\s*,\s*(-?\d+)\s*,\s*(-?\d+)\s*,\s*(-?\d+)\s*[,)]");
        int checkedWindows = 0;
        foreach (var dir in new[] { "Views", "Platform", "Services", "" })
        foreach (var file in Directory.EnumerateFiles(Path.Join(gui, dir), "*.cs"))
        {
            var source = File.ReadAllText(file);
            foreach (Match declaration in declarations.Matches(source))
            {
                // The tag manager and tag picker share a declaration with two different heights.
                int start = declaration.Index + declaration.Length;
                var args = source[start..source.IndexOf(';', start)];
                foreach (var branch in new[] { "$1", "$2" })
                {
                    var size = sizes.Match(conditional.Replace(args, branch));
                    Assert.True(size.Success, $"Missing window dimensions in {file} at {declaration.Index}.");
                    var dimensions = size.Groups.Cast<Group>().Skip(1).Select(g => int.Parse(g.Value)).ToArray();
                    Assert.InRange(dimensions[2], 1, dimensions[0]);
                    Assert.InRange(dimensions[3], 1, dimensions[1]);
                    if (!conditional.IsMatch(args)) break;
                }
                checkedWindows++;
            }
        }
        Assert.True(checkedWindows >= 40, $"Only checked {checkedWindows} window specifications.");
    }

    private static readonly WorkArea Primary = new(0, 40, 1920, 1040, 1);

    [Fact]
    public void TinyLegacyDimensionsRespectMinimumAndLeaveFrameInsideWorkArea()
    {
        var layout = WindowLayout.Restore(new(1919, 1079, -1, 0), Primary, 16, 39);
        Assert.Equal(900, layout.Width);
        Assert.Equal(560, layout.Height);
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
    public void SmallDesktopLowersMinimum()
    {
        var layout = WindowLayout.Restore(default, new(0, 0, 1280, 900, 2), 16, 39);
        Assert.Equal((624d, 411d), (layout.Width, layout.Height));
        Assert.Equal((layout.Width, layout.Height), (layout.MinWidth, layout.MinHeight));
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

    [Fact]
    public void SplitAndToolbarRespectActualAvailableWidth()
    {
        Assert.Equal(520, ExplorerLayout.ListMinimum);
        Assert.Equal(320, ExplorerLayout.DetailsMaximum(844));
        Assert.Equal(320, ExplorerLayout.DetailsMaximum(640));
        Assert.Equal(376, ExplorerLayout.DetailsMaximum(900));
        Assert.Equal(600, ExplorerLayout.FilterOverlayWidth);
        Assert.True(ExplorerLayout.UseMore(703));
        Assert.False(ExplorerLayout.UseMore(704));
    }
}
