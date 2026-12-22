using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface IChromiumArgumentBuilder
{
    IReadOnlyList<string> Build(ChromiumArgumentContext context);
}
