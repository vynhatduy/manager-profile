using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface IWindowLayoutCalculator
{
    (int Rows, int Columns) ComputeAutoGrid(int windowCount);
    IReadOnlyList<WindowBounds> Calculate(int windowCount, ScreenWorkArea workArea, WindowLayoutOptions options);
}
