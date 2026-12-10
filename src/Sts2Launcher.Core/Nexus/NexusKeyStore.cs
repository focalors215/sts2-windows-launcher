using System.Security.Cryptography;
using System.Text;
using Sts2Launcher.Core.Steam;

namespace Sts2Launcher.Core.Nexus;

/// <summary>Keeps the NexusMods personal API key encrypted (DPAPI on Windows) in the launcher's data folder.</summary>
public sealed class NexusKeyStore(string filePath, ISecretProtector protector)
{
    public string? Load()
    {
        if (!File.Exists(filePath)) return null;
        try
        {
            string key = Encoding.UTF8.GetString(protector.Unprotect(File.ReadAllBytes(filePath))).Trim();
            return key.Length > 0 ? key : null;
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or PlatformNotSupportedException)
        {
            return null;
        }
    }

    public void Save(string key)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        string temp = filePath + ".tmp";
        File.WriteAllBytes(temp, protector.Protect(Encoding.UTF8.GetBytes(key.Trim())));
        File.Move(temp, filePath, overwrite: true);
    }

    public void Clear()
    {
        if (File.Exists(filePath)) File.Delete(filePath);
    }
}
