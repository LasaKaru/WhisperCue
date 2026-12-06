using System.Security.Cryptography;
using System.Text;

namespace HelaO2WhisperCue.Services;

/// <summary>Encrypts settings (which contain the CV) for the current Windows user with DPAPI.</summary>
public static class SecureStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("HelaO2.WhisperCue.settings.v1");

    public static bool IsAvailable => OperatingSystem.IsWindows();

    public static byte[] Protect(string text)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("DPAPI is only available on Windows.");
        return ProtectedData.Protect(Encoding.UTF8.GetBytes(text), Entropy, DataProtectionScope.CurrentUser);
    }

    public static string Unprotect(byte[] data)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("DPAPI is only available on Windows.");
        return Encoding.UTF8.GetString(ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser));
    }
}
