using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Windows;

public sealed class WindowLayoutCalculator : IWindowLayoutCalculator
{
    public (int Rows, int Columns) ComputeAutoGrid(int windowCount)
    {
        if (windowCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(windowCount), windowCount, "Window count must be greater than zero.");
        }

        var cols = (int)Math.Ceiling(Math.Sqrt(windowCount));
        var rows = (int)Math.Ceiling((double)windowCount / cols);
        return (rows, cols);
    }

    public IReadOnlyList<WindowBounds> Calculate(int windowCount, ScreenWorkArea workArea, WindowLayoutOptions options)
    {
        ArgumentNullException.ThrowIfNull(workArea);
        ArgumentNullException.ThrowIfNull(options);

        if (windowCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(windowCount), windowCount, "Window count cannot be negative.");
        }

        if (workArea.Width <= 0 || workArea.Height <= 0)
        {
            throw new ArgumentException("ScreenWorkArea Width and Height must be positive.", nameof(workArea));
        }

        if (windowCount == 0)
        {
            return [];
        }

        var maxPadding = Math.Max(0, (Math.Min(workArea.Width, workArea.Height) - 1) / 2);
        var padding = Math.Clamp(options.Padding, 0, maxPadding);
        var innerX = workArea.X + padding;
        var innerY = workArea.Y + padding;
        var innerWidth = Math.Max(1, workArea.Width - 2 * padding);
        var innerHeight = Math.Max(1, workArea.Height - 2 * padding);

        return options.Mode switch
        {
            WindowLayoutMode.AutoGrid => CalculateAutoGrid(windowCount, innerX, innerY, innerWidth, innerHeight, options.Gap),
            WindowLayoutMode.CustomGrid => CalculateCustomGrid(windowCount, innerX, innerY, innerWidth, innerHeight, options.Rows, options.Columns, options.Gap),
            WindowLayoutMode.Cascade => CalculateCascade(windowCount, innerX, innerY, innerWidth, innerHeight, options),
            _ => throw new ArgumentOutOfRangeException(nameof(options), options.Mode, "Unsupported window layout mode."),
        };
    }

    private IReadOnlyList<WindowBounds> CalculateAutoGrid(
        int windowCount,
        int innerX,
        int innerY,
        int innerWidth,
        int innerHeight,
        int rawGap)
    {
        var (rows, cols) = ComputeAutoGrid(windowCount);
        return CalculateGridCells(windowCount, innerX, innerY, innerWidth, innerHeight, rows, cols, rawGap);
    }

    private static IReadOnlyList<WindowBounds> CalculateCustomGrid(
        int windowCount,
        int innerX,
        int innerY,
        int innerWidth,
        int innerHeight,
        int rows,
        int cols,
        int rawGap)
    {
        if (rows <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(rows), rows, "Grid rows must be at least 1.");
        }

        if (cols <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(cols), cols, "Grid columns must be at least 1.");
        }

        return CalculateGridCells(windowCount, innerX, innerY, innerWidth, innerHeight, rows, cols, rawGap);
    }

    private static IReadOnlyList<WindowBounds> CalculateGridCells(
        int windowCount,
        int innerX,
        int innerY,
        int innerWidth,
        int innerHeight,
        int rows,
        int cols,
        int rawGap)
    {
        var requestedGap = Math.Max(0, rawGap);
        var maxGapX = cols > 1 ? Math.Max(0, (innerWidth - cols) / (cols - 1)) : 0;
        var maxGapY = rows > 1 ? Math.Max(0, (innerHeight - rows) / (rows - 1)) : 0;
        var gapX = Math.Min(requestedGap, maxGapX);
        var gapY = Math.Min(requestedGap, maxGapY);

        var usableWidth = Math.Max(cols, innerWidth - gapX * (cols - 1));
        var usableHeight = Math.Max(rows, innerHeight - gapY * (rows - 1));

        var baseW = usableWidth / cols;
        var remW = usableWidth % cols;
        var baseH = usableHeight / rows;
        var remH = usableHeight % rows;

        var totalSlots = rows * cols;
        var results = new List<WindowBounds>(windowCount);

        for (var i = 0; i < windowCount; i++)
        {
            var slot = i % totalSlots;
            var row = slot / cols;
            var col = slot % cols;

            var width = Math.Max(1, baseW + (col < remW ? 1 : 0));
            var height = Math.Max(1, baseH + (row < remH ? 1 : 0));
            var x = innerX + col * (baseW + gapX) + Math.Min(col, remW);
            var y = innerY + row * (baseH + gapY) + Math.Min(row, remH);

            results.Add(new WindowBounds(x, y, width, height));
        }

        return results;
    }

    private static IReadOnlyList<WindowBounds> CalculateCascade(
        int windowCount,
        int innerX,
        int innerY,
        int innerWidth,
        int innerHeight,
        WindowLayoutOptions options)
    {
        var widthRatio = Math.Clamp(options.CascadeWidthRatio, 0.3, 1.0);
        var heightRatio = Math.Clamp(options.CascadeHeightRatio, 0.3, 1.0);

        var winWidth = Math.Clamp((int)Math.Round(innerWidth * widthRatio), 1, innerWidth);
        var winHeight = Math.Clamp((int)Math.Round(innerHeight * heightRatio), 1, innerHeight);

        var maxOffsetX = Math.Max(0, innerWidth - winWidth);
        var maxOffsetY = Math.Max(0, innerHeight - winHeight);
        var stepX = Math.Max(0, options.CascadeOffsetX);
        var stepY = Math.Max(0, options.CascadeOffsetY);

        int cycle;
        if (stepX == 0 && stepY == 0)
        {
            cycle = 1;
        }
        else
        {
            var slotsX = stepX > 0 ? (maxOffsetX / stepX) + 1 : int.MaxValue;
            var slotsY = stepY > 0 ? (maxOffsetY / stepY) + 1 : int.MaxValue;
            cycle = Math.Max(1, Math.Min(slotsX, slotsY));
        }

        var results = new List<WindowBounds>(windowCount);
        for (var i = 0; i < windowCount; i++)
        {
            var slot = i % cycle;
            var dx = Math.Min(slot * stepX, maxOffsetX);
            var dy = Math.Min(slot * stepY, maxOffsetY);
            results.Add(new WindowBounds(innerX + dx, innerY + dy, winWidth, winHeight));
        }

        return results;
    }
}
