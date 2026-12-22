using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface IWindowManager
{
    Task<WindowArrangeResult> ArrangeWindowsAsync(
        IReadOnlyList<WindowTarget> targets,
        ScreenWorkArea workArea,
        WindowLayoutOptions options,
        CancellationToken cancellationToken = default);
}
