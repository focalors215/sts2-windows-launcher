using System.Security.Cryptography;
using System.Text;
using Sts2Launcher.Core.Steam;

namespace Sts2Launcher.Core.IO;

/// <summary>One secret (API key, password) kept encrypted with <see cref="ISecretProtector"/> (DPAPI on Windows).</summary>
public class SecretFile(string filePath, ISecretProtector protector)
{
    public bool Exists => File.Exists(filePath);

    public string? Load()
    {
        if (!File.Exists(filePath)) return null;
        try
        {
            string value = Encoding.UTF8.GetString(protector.Unprotect(File.ReadAllBytes(filePath)));
            return value.Length > 0 ? value : null;
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or PlatformNotSupportedException)
        {
            return null;
        }
    }

    public void Save(string value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        string temp = filePath + ".tmp";
        File.WriteAllBytes(temp, protector.Protect(Encoding.UTF8.GetBytes(value)));
        File.Move(temp, filePath, overwrite: true);
    }

    public void Clear()
    {
        if (File.Exists(filePath)) File.Delete(filePath);
    }
}
