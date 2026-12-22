using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface IFingerprintGenerator
{
    FingerprintProfile Generate(FingerprintGenerationOptions options);
}
