using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface IBrowserProcessStarter
{
    IBrowserProcessHandle Start(string executablePath, IReadOnlyList<string> arguments);
}
