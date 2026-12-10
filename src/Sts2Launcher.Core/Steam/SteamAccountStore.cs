using System.Security.Cryptography;
using System.Text.Json;

namespace Sts2Launcher.Core.Steam;

/// <summary>Encrypts secrets at rest. On Windows this is DPAPI, tied to the current Windows user.</summary>
public interface ISecretProtector
{
    byte[] Protect(byte[] plain);
    byte[] Unprotect(byte[] protectedData);
}

public sealed class DpapiProtector : ISecretProtector
{
    private static readonly byte[] Entropy = "Sts2Launcher.SteamAccount.v1"u8.ToArray();

    public byte[] Protect(byte[] plain)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("保存 Steam 登录需要 Windows。");
        return ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
    }

    public byte[] Unprotect(byte[] protectedData)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("保存 Steam 登录需要 Windows。");
        return ProtectedData.Unprotect(protectedData, Entropy, DataProtectionScope.CurrentUser);
    }
}

/// <summary>The remembered Steam sign-in. Never contains the password.</summary>
public sealed class SteamAccount
{
    public string AccountName { get; set; } = "";
    public string RefreshToken { get; set; } = "";
    public string? GuardData { get; set; }
}

/// <summary>
/// Keeps the refresh token and Steam Guard data in one DPAPI-encrypted file. A file that cannot be decrypted
/// (copied from another PC or Windows user) is treated as "not signed in".
/// </summary>
public sealed class SteamAccountStore(string filePath, ISecretProtector protector)
{
    public string FilePath { get; } = filePath;

    public SteamAccount? Load()
    {
        if (!File.Exists(FilePath)) return null;
        try
        {
            byte[] plain = protector.Unprotect(File.ReadAllBytes(FilePath));
            var account = JsonSerializer.Deserialize<SteamAccount>(plain);
            return account is { AccountName.Length: > 0, RefreshToken.Length: > 0 } ? account : null;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or IOException or PlatformNotSupportedException)
        {
            return null;
        }
    }

    public void Save(SteamAccount account)
    {
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(account);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            string temp = FilePath + ".tmp";
            File.WriteAllBytes(temp, protector.Protect(plain));
            File.Move(temp, FilePath, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <summary>Forgets the refresh token but keeps Steam Guard data, so the next sign-in on this PC needs no email code.</summary>
    public void SignOut()
    {
        var account = Load();
        if (account?.GuardData is { Length: > 0 } guard)
        {
            Save(new SteamAccount { AccountName = account.AccountName, RefreshToken = "", GuardData = guard });
            return;
        }
        if (File.Exists(FilePath)) File.Delete(FilePath);
    }

    /// <summary>Guard data saved for this account name, even after sign-out.</summary>
    public string? GuardDataFor(string accountName)
    {
        if (!File.Exists(FilePath)) return null;
        try
        {
            var account = JsonSerializer.Deserialize<SteamAccount>(protector.Unprotect(File.ReadAllBytes(FilePath)));
            return account != null && string.Equals(account.AccountName, accountName, StringComparison.OrdinalIgnoreCase)
                ? account.GuardData
                : null;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or IOException or PlatformNotSupportedException)
        {
            return null;
        }
    }
}
