namespace ManagerProfile.Core.Models;

public enum WindowLayoutMode
{
    AutoGrid = 0,
    CustomGrid = 1,
    Cascade = 2,
}

public sealed record ScreenWorkArea(int X, int Y, int Width, int Height);

public sealed class WindowLayoutOptions
{
    public WindowLayoutMode Mode { get; init; } = WindowLayoutMode.AutoGrid;
    public int Rows { get; init; } = 2;
    public int Columns { get; init; } = 2;
    public int Padding { get; init; } = 8;
    public int Gap { get; init; } = 8;
    public int CascadeOffsetX { get; init; } = 36;
    public int CascadeOffsetY { get; init; } = 32;
    public double CascadeWidthRatio { get; init; } = 0.72;
    public double CascadeHeightRatio { get; init; } = 0.76;
}

public sealed record WindowTarget(Guid ProfileId, int ProcessId, int? ProcessGroupId = null);

public sealed record WindowArrangeResult(
    bool Success,
    int ArrangedCount,
    int RequestedCount,
    string? Message = null);
