using ManagerProfile.Core.Models;
using ManagerProfile.Core.Windows;

namespace ManagerProfile.Core.Tests;

public sealed class WindowLayoutCalculatorTests
{
    private readonly WindowLayoutCalculator _calculator = new();

    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(2, 1, 2)]
    [InlineData(3, 2, 2)]
    [InlineData(4, 2, 2)]
    [InlineData(5, 2, 3)]
    [InlineData(6, 2, 3)]
    [InlineData(7, 3, 3)]
    [InlineData(8, 3, 3)]
    [InlineData(9, 3, 3)]
    [InlineData(10, 3, 4)]
    [InlineData(11, 3, 4)]
    [InlineData(12, 3, 4)]
    [InlineData(13, 4, 4)]
    [InlineData(14, 4, 4)]
    [InlineData(15, 4, 4)]
    [InlineData(16, 4, 4)]
    public void ComputeAutoGrid_MatchesExpectedDimensions_For1To16Windows(int count, int expectedRows, int expectedCols)
    {
        var (rows, cols) = _calculator.ComputeAutoGrid(count);
        Assert.Equal(expectedRows, rows);
        Assert.Equal(expectedCols, cols);
    }

    [Fact]
    public void Calculate_AutoGrid_AllCounts1To16_StayWithinBounds_AndNonNegativeSizes()
    {
        var area = new ScreenWorkArea(0, 0, 1920, 1080);
        var options = new WindowLayoutOptions { Mode = WindowLayoutMode.AutoGrid, Padding = 10, Gap = 8 };

        for (var count = 1; count <= 16; count++)
        {
            var rects = _calculator.Calculate(count, area, options);
            Assert.Equal(count, rects.Count);
            AssertAllInside(rects, area, options.Padding);

            // Check no overlap between distinct windows in AutoGrid.
            for (var i = 0; i < rects.Count; i++)
            {
                for (var j = i + 1; j < rects.Count; j++)
                {
                    Assert.False(Intersects(rects[i], rects[j]), $"Count={count}: rect {i} overlaps rect {j}.");
                }
            }
        }
    }

    [Fact]
    public void Calculate_SecondaryMonitorWithNonZeroOffset_WithPaddingAndGap_FitsExactly()
    {
        var secondary = new ScreenWorkArea(-1920, 100, 1920, 1040);
        var options = new WindowLayoutOptions { Mode = WindowLayoutMode.CustomGrid, Rows = 2, Columns = 2, Padding = 12, Gap = 16 };

        var rects = _calculator.Calculate(4, secondary, options);
        Assert.Equal(4, rects.Count);
        AssertAllInside(rects, secondary, options.Padding);

        Assert.Equal(-1908, rects[0].X);
        Assert.Equal(112, rects[0].Y);
        Assert.Equal(940, rects[0].Width);
        Assert.Equal(500, rects[0].Height);
        // Right column meets exact right inner boundary (-1920 + 1920 - 12 = -12).
        Assert.Equal(-12, rects[1].X + rects[1].Width);
        // Bottom row meets exact bottom inner boundary (100 + 1040 - 12 = 1128).
        Assert.Equal(1128, rects[2].Y + rects[2].Height);
    }

    [Fact]
    public void Calculate_CustomGrid_WrapsOverflowCleanlyInsideBounds()
    {
        var area = new ScreenWorkArea(1920, 0, 1280, 720);
        var options = new WindowLayoutOptions { Mode = WindowLayoutMode.CustomGrid, Rows = 1, Columns = 2, Padding = 10, Gap = 10 };

        var rects = _calculator.Calculate(5, area, options);
        Assert.Equal(5, rects.Count);
        AssertAllInside(rects, area, options.Padding);
        Assert.Equal(rects[0], rects[2]);
        Assert.Equal(rects[1], rects[3]);
        Assert.Equal(rects[0], rects[4]);
    }

    [Fact]
    public void Calculate_Cascade_StepsDiagonally_AndWrapsInsideWorkArea()
    {
        var area = new ScreenWorkArea(200, 50, 1000, 600);
        var options = new WindowLayoutOptions
        {
            Mode = WindowLayoutMode.Cascade,
            Padding = 10,
            CascadeOffsetX = 40,
            CascadeOffsetY = 30,
            CascadeWidthRatio = 0.8,
            CascadeHeightRatio = 0.8,
        };

        var rects = _calculator.Calculate(16, area, options);
        Assert.Equal(16, rects.Count);
        AssertAllInside(rects, area, options.Padding);

        Assert.Equal(rects[0].X + 40, rects[1].X);
        Assert.Equal(rects[0].Y + 30, rects[1].Y);

        // Inner: 980x580; window: 784x464; maxOffset: 196x116 -> slotsX=5, slotsY=4 -> cycle=4.
        Assert.Equal(rects[0], rects[4]);
    }

    [Fact]
    public void Calculate_TinyAreaAndZeroWindows_AndInvalidArguments()
    {
        var tiny = new ScreenWorkArea(0, 0, 4, 4);
        var rects = _calculator.Calculate(4, tiny, new WindowLayoutOptions { Padding = 50, Gap = 50 });
        Assert.Equal(4, rects.Count);
        AssertAllInside(rects, tiny, 0);

        Assert.Empty(_calculator.Calculate(0, new ScreenWorkArea(0, 0, 800, 600), new WindowLayoutOptions()));
        Assert.Throws<ArgumentException>(() => _calculator.Calculate(1, new ScreenWorkArea(0, 0, 0, 600), new WindowLayoutOptions()));
        Assert.Throws<ArgumentOutOfRangeException>(() => _calculator.Calculate(-1, new ScreenWorkArea(0, 0, 800, 600), new WindowLayoutOptions()));
        Assert.Throws<ArgumentOutOfRangeException>(() => _calculator.Calculate(2, new ScreenWorkArea(0, 0, 800, 600), new WindowLayoutOptions { Mode = WindowLayoutMode.CustomGrid, Rows = 0 }));
    }

    private static void AssertAllInside(IReadOnlyList<WindowBounds> rects, ScreenWorkArea area, int padding)
    {
        foreach (var r in rects)
        {
            Assert.True(r.Width >= 1, $"Width must be >= 1, got {r.Width}.");
            Assert.True(r.Height >= 1, $"Height must be >= 1, got {r.Height}.");
            Assert.True(r.X >= area.X + padding, $"X={r.X} < {area.X + padding}.");
            Assert.True(r.Y >= area.Y + padding, $"Y={r.Y} < {area.Y + padding}.");
            Assert.True(r.X + r.Width <= area.X + area.Width - padding, $"Right={r.X + r.Width} > {area.X + area.Width - padding}.");
            Assert.True(r.Y + r.Height <= area.Y + area.Height - padding, $"Bottom={r.Y + r.Height} > {area.Y + area.Height - padding}.");
        }
    }

    private static bool Intersects(WindowBounds a, WindowBounds b) =>
        a.X < b.X + b.Width && a.X + a.Width > b.X &&
        a.Y < b.Y + b.Height && a.Y + a.Height > b.Y;
}
