using ManagerProfile.Core.Security;

namespace ManagerProfile.Platform.Security;

public static class SecretProtectorFactory
{
    public static ISecretProtector Create(string? keyFilePath = null)
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsDpapiSecretProtector();
        }

        var path = string.IsNullOrWhiteSpace(keyFilePath)
            ? AesGcmSecretProtector.GetDefaultKeyFilePath()
            : keyFilePath;
        return new AesGcmSecretProtector(path);
    }
}
